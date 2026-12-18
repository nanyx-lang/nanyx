//! The native runner: a Wasmtime that runs one Nanyx program, carried in its own executable.
//!
//! `nanyx build --native` writes a copy of this executable with the program's component, compiled ahead of time by
//! Cranelift, appended after it and a trailer after that. Run with a trailer, the executable runs the program it
//! carries; run without one, it is the tool that writes those executables (`bundle`). The program stays a
//! WebAssembly component in Wasmtime's sandbox: it reaches only the WASI 0.3 interfaces linked here, and only the
//! current directory of the file system.

use std::fs;
use std::io::Write;
use std::path::{Path, PathBuf};
use std::process::ExitCode;

use wasmtime::component::{Component, Linker, ResourceTable};
use wasmtime::{Config, Engine, Store, Trap};
use wasmtime_wasi::p3::bindings::Command;
use wasmtime_wasi::{FsPerms, I32Exit, WasiCtx, WasiCtxView, WasiView};
use wasmtime_wasi_http::{WasiHttpCtx, WasiHttpCtxView, WasiHttpView};

/// Ends an executable that carries a program, after the program's length as a little-endian `u64`.
const MAGIC: &[u8; 8] = b"NYXNATV1";
const TRAILER_LENGTH: usize = 16;

/// The engine both ends use. A compiled component only loads in an engine configured as the one that compiled it,
/// so `bundle` and the run share this one function.
fn engine() -> wasmtime::Result<Engine> {
    let mut config = Config::new();
    config.wasm_component_model_async(true);
    config.wasm_tail_call(true);
    Engine::new(&config)
}

struct Program {
    wasi: WasiCtx,
    http: WasiHttpCtx,
    table: ResourceTable,
}

impl WasiView for Program {
    fn ctx(&mut self) -> WasiCtxView<'_> {
        WasiCtxView {
            ctx: &mut self.wasi,
            table: &mut self.table,
        }
    }
}

impl WasiHttpView for Program {
    fn http(&mut self) -> WasiHttpCtxView<'_> {
        WasiHttpCtxView {
            ctx: &mut self.http,
            table: &mut self.table,
            hooks: Default::default(),
        }
    }
}

/// The program this executable carries, if it carries one.
fn carried(executable: &[u8]) -> Option<&[u8]> {
    let trailer = executable.len().checked_sub(TRAILER_LENGTH)?;
    if &executable[trailer + 8..] != MAGIC {
        return None;
    }
    let length = u64::from_le_bytes(executable[trailer..trailer + 8].try_into().ok()?) as usize;
    let start = trailer.checked_sub(length)?;
    Some(&executable[start..trailer])
}

/// The name a program knows `directory` by: its absolute path, written with `/`, as `nanyx run` names it.
fn guest_name(directory: &Path) -> String {
    let name = directory.to_string_lossy().replace('\\', "/");
    if name.len() > 1 && name.ends_with('/') && !name.ends_with(":/") {
        name.trim_end_matches('/').to_string()
    } else {
        name
    }
}

/// Runs the compiled component `compiled` with this process's arguments, environment and standard streams, and the
/// current directory as `.` and by its absolute path, as `nanyx run` gives a program.
async fn run(compiled: &[u8]) -> wasmtime::Result<ExitCode> {
    let engine = engine()?;
    // Safety: the bytes are a component that `bundle` compiled with this same engine configuration and appended to
    // this executable, and a mismatch of Wasmtime version or configuration is reported, not run.
    let component = unsafe { Component::deserialize(&engine, compiled)? };
    let mut linker = Linker::<Program>::new(&engine);
    wasmtime_wasi::p3::add_to_linker(&mut linker)?;
    wasmtime_wasi_http::p3::add_to_linker(&mut linker)?;

    let current = std::env::current_dir()?;
    let mut wasi = WasiCtx::builder();
    wasi.inherit_stdio()
        .inherit_env()
        .args(&std::env::args().collect::<Vec<_>>());
    wasi.preopened_dir(&current, ".", FsPerms::ReadWrite)?;
    wasi.preopened_dir(&current, guest_name(&current), FsPerms::ReadWrite)?;
    let program = Program {
        wasi: wasi.build(),
        http: WasiHttpCtx::new(),
        table: ResourceTable::new(),
    };
    let mut store = Store::new(&engine, program);

    let command = Command::instantiate_async(&mut store, &component, &linker).await?;
    let result = store
        .run_concurrent(async move |store| command.wasi_cli_run().call_run(store).await)
        .await;
    match result {
        Ok(Ok(Ok(()))) => Ok(ExitCode::SUCCESS),
        Ok(Ok(Err(()))) => Ok(ExitCode::FAILURE),
        Ok(Err(error)) | Err(error) => {
            if let Some(I32Exit(code)) = error.downcast_ref::<I32Exit>() {
                return Ok(ExitCode::from(*code as u8));
            }
            // A crash has already written its message and stack to stderr before it reaches `unreachable`, so only
            // a trap of another kind, such as running out of stack, needs saying.
            match error.downcast_ref::<Trap>() {
                Some(Trap::UnreachableCodeReached) => Ok(ExitCode::FAILURE),
                Some(trap) => {
                    eprintln!("error: the program stopped: {trap}");
                    Ok(ExitCode::FAILURE)
                }
                None => Err(error),
            }
        }
    }
}

/// Writes `output`: this executable with the component in `input` compiled and appended to it.
fn bundle(input: &Path, output: &Path) -> wasmtime::Result<()> {
    let engine = engine()?;
    let component = Component::from_file(&engine, input)?;
    // Only a command runs on its own: a component that serves HTTP, or a library, has no `wasi:cli/run` to call.
    let runs = component
        .component_type()
        .exports(&engine)
        .any(|(name, _)| name.starts_with("wasi:cli/run@0.3"));
    if !runs {
        wasmtime::bail!("it doesn't export wasi:cli/run@0.3: only a command can be a native executable yet, not a server or a library");
    }
    let compiled = component.serialize()?;
    let runner = fs::read(std::env::current_exe()?)?;
    let mut file = fs::File::create(output)?;
    file.write_all(&runner)?;
    file.write_all(&compiled)?;
    file.write_all(&(compiled.len() as u64).to_le_bytes())?;
    file.write_all(MAGIC)?;
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        fs::set_permissions(output, fs::Permissions::from_mode(0o755))?;
    }
    Ok(())
}

#[tokio::main]
async fn main() -> ExitCode {
    let executable = match std::env::current_exe().and_then(fs::read) {
        Ok(bytes) => bytes,
        Err(error) => {
            eprintln!("error: can't read this executable: {error}");
            return ExitCode::FAILURE;
        }
    };
    if let Some(compiled) = carried(&executable) {
        return match run(compiled).await {
            Ok(code) => code,
            Err(error) => {
                eprintln!("error: {error:?}");
                ExitCode::FAILURE
            }
        };
    }
    let arguments: Vec<String> = std::env::args().skip(1).collect();
    match arguments.as_slice() {
        [command, input, output] if command == "bundle" => {
            match bundle(&PathBuf::from(input), &PathBuf::from(output)) {
                Ok(()) => ExitCode::SUCCESS,
                Err(error) => {
                    eprintln!("error: {error:?}");
                    ExitCode::FAILURE
                }
            }
        }
        _ => {
            eprintln!("usage: nanyx-native-runner bundle <component.wasm> <executable>");
            ExitCode::from(2)
        }
    }
}
