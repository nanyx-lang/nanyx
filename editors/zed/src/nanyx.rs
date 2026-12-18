//! Starts the Nanyx language server, `nanyx lsp`, for Zed. The grammar and the queries in `languages/nanyx` give the
//! highlighting, outline and brackets; the server gives the rest.

use zed_extension_api::{self as zed, settings::LspSettings, LanguageServerId, Result};

struct NanyxExtension;

impl NanyxExtension {
    /// The `nanyx` to run: the `lsp.nanyx.binary.path` setting, or else the one on the worktree's PATH.
    fn executable(&self, worktree: &zed::Worktree, settings: &Option<LspSettings>) -> Result<String> {
        if let Some(path) = settings.as_ref().and_then(|s| s.binary.as_ref()).and_then(|b| b.path.clone()) {
            return Ok(path);
        }
        worktree.which("nanyx").ok_or_else(|| {
            "The Nanyx compiler, nanyx, isn't on your PATH. Install it (https://nanyx.dev/docs/getting-started/installation), \
             or set lsp.nanyx.binary.path in Zed's settings to where it is."
                .to_string()
        })
    }
}

impl zed::Extension for NanyxExtension {
    fn new() -> Self {
        NanyxExtension
    }

    fn language_server_command(
        &mut self,
        _language_server_id: &LanguageServerId,
        worktree: &zed::Worktree,
    ) -> Result<zed::Command> {
        let settings = LspSettings::for_worktree("nanyx", worktree).ok();
        let command = self.executable(worktree, &settings)?;
        // Zed shows no code lenses, so the types of top-level defs are inlay hints, as Zed draws them, unless the
        // settings give the arguments.
        let args = settings
            .as_ref()
            .and_then(|s| s.binary.as_ref())
            .and_then(|b| b.arguments.clone())
            .unwrap_or_else(|| vec!["lsp".into(), "--top-level-type-hints".into(), "inlay".into()]);
        let env = settings
            .as_ref()
            .and_then(|s| s.binary.as_ref())
            .and_then(|b| b.env.clone())
            .map(|env| env.into_iter().collect())
            .unwrap_or_else(|| worktree.shell_env());
        Ok(zed::Command { command, args, env })
    }
}

zed::register_extension!(NanyxExtension);
