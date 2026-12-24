namespace NyxCompiler

open System.IO
open System.Reflection
open System.Text.RegularExpressions
open Parser.Program

/// The compiler intrinsics: the few operations the standard library is written over because they cannot
/// be expressed in Nanyx itself. This is the one place that lists them and their types.
///
/// They are in scope only while a standard-library module is being checked, never in user code. The
/// WebAssembly backend lowers a call to one of them onto a helper function it emits with the module
/// (see `runtimeHelpers` in Transpiler.Wasm.WasmRuntime).
module Intrinsics =
    /// Every intrinsic name starts with this, which keeps them out of the way of ordinary identifiers.
    let prefix = "__nanyx_"

    let private stringTy = TyPrimitive "string"
    let private intTy = TyPrimitive "int"
    let private floatTy = TyPrimitive "float"
    let private unitTy = TyPrimitive "unit"
    let private i32Ty = SizedInteger.ty SizedInteger.Int32

    /// The input type of a function taking several arguments: a positional record, as inference builds it.
    let private tuple (items: Ty list) =
        TyRecord(items |> List.mapi (fun index ty -> string index, ty) |> Map.ofList, FieldOrder.none)

    let private elementVar = TyVar.ordinary (-1) (Some "a")
    let private element = TyVar elementVar
    let private listOf = Lists.ofType

    /// Writes a string to standard error, with nothing added: what `crash` writes.
    let writeStderr = prefix + "write_stderr"
    /// The number of bytes in a string.
    let stringLength = prefix + "string_length"
    /// The byte at an index of a string, or -1 when the index is out of range.
    let stringByteAt = prefix + "string_byte_at"
    /// A new string holding `count` bytes of a string from `start`; both are clamped to the string.
    let stringSlice = prefix + "string_slice"
    /// A new one-byte string.
    let stringFromByte = prefix + "string_from_byte"
    /// A new string holding the bytes of an `Array(UInt8)`, which keeps them a byte each in order as a string does: one copy.
    let stringFromBytes = prefix + "string_from_bytes"
    /// A new string holding a list's strings with a separator between each pair, each copied once.
    let stringJoin = prefix + "string_join"
    /// A new string holding a string's bytes, with `delta` added to each from `low` to `high`, in one allocation: what
    /// changes the case of the ASCII letters.
    let stringShiftBytes = prefix + "string_shift_bytes"
    /// A new string of a length (empty for a length of 0 or less) whose bytes are not yet written, and `count` bytes of a
    /// string from `start` written into it at an index for the first time: how the standard library makes a string whose
    /// length it knows in one allocation, writing each byte once before anything reads the string, as `arrayNew` and
    /// `arrayWrite` make an array. The standard library checks each stretch is in range.
    let stringNew = prefix + "string_new"
    let stringWrite = prefix + "string_write"
    /// The byte index of the first occurrence of a string in another that starts from one index to another, or -1. An
    /// empty one is found at the first index, unless that is past the second.
    let stringIndexBetween = prefix + "string_index_between"
    /// A list with an element added at the front.
    let listCons = prefix + "list_cons"
    /// The square root of a float (NaN for a negative one).
    let floatSqrt = prefix + "float_sqrt"
    /// The largest whole float not above a float.
    let floatFloor = prefix + "float_floor"
    /// The smallest whole float not below a float.
    let floatCeil = prefix + "float_ceil"
    /// A float with its fraction dropped, towards zero.
    let floatTrunc = prefix + "float_trunc"
    /// The 64-bit word at an index of the table of powers of five that reading a float uses (see the backend's
    /// `PowersOfFive`).
    let powerOfFive = prefix + "power_of_five"
    /// The float whose 64 bits, as IEEE 754 lays them out, are an int's.
    let floatFromBits = prefix + "float_from_bits"
    /// A whole float as an int. A float that is NaN, infinite or out of the range of `int` stops the program.
    let floatToInt = prefix + "float_to_int"
    /// An int as a float: the nearest one, which is exact up to 2^53. It never fails.
    let intToFloat = prefix + "int_to_float"
    /// An int as a value of the sized integer type it is taken as (see `SizedInteger`), which stops the program when it
    /// does not fit that type, or as the nearest `Float32`.
    let fromInt = prefix + "from_int"
    /// `+`, `-` and `*` on two integers of the type they are taken at that keep the low bits of the result: they wrap
    /// around past the type's range rather than stop the program.
    let wrappingAdd = prefix + "wrapping_add"
    let wrappingSub = prefix + "wrapping_sub"
    let wrappingMul = prefix + "wrapping_mul"
    /// The bitwise operations on integers of the type they are taken at, an int, a `UInt32` or a `UInt64`: and, or,
    /// exclusive or and not.
    let bitAnd = prefix + "bit_and"
    let bitOr = prefix + "bit_or"
    let bitXor = prefix + "bit_xor"
    let bitNot = prefix + "bit_not"
    /// The bits of such an integer moved by a count, an int taken modulo how many bits the type has: left, right keeping
    /// the sign, and right filling with zeros.
    let shiftLeft = prefix + "shift_left"
    let shiftRight = prefix + "shift_right"
    let shiftRightUnsigned = prefix + "shift_right_unsigned"
    /// The bits of such an integer turned by a count, taken as a shift's is, those that fall off one end coming in at the
    /// other.
    let rotateLeft = prefix + "rotate_left"
    let rotateRight = prefix + "rotate_right"
    /// An integer as one of the integer type it is taken as: its bits, sign- or zero-extended or cut to the target's.
    /// The prelude's conversions check first that the value fits.
    let intCast = prefix + "int_cast"
    /// A number as the floating-point type it is taken as, `float` or `Float32`: the nearest one.
    let toFloat = prefix + "to_float"
    /// Two values of a type the compiler orders (see `WellKnownContexts.ordering`) put in order by their structure:
    /// negative when the first comes first, 0 when they are equal, positive when it comes after. Floats are in a
    /// total order, with NaN after every other float.
    let compare = prefix + "compare"
    /// The hash of a value of a type the compiler hashes (see `WellKnownContexts.hashing`), by its structure: values
    /// that `==` compares equal by their structure have the same hash.
    let hash = prefix + "hash"
    /// The map a store holds (see `Maps.storeOf`): the store is what the map holds, as it is, which the prelude keeps
    /// in its shape.
    let mapOfStore = prefix + "map_of_store"
    /// The store a map holds, as it was made of.
    let mapStore = prefix + "map_store"
    /// The set a store holds (see `Sets.storeOf`), as it is.
    let setOfStore = prefix + "set_of_store"
    /// The store a set holds, as it was made of.
    let setStore = prefix + "set_store"
    /// The number a measured value is stored as, its number of its dimension's default storage units, as it is (see
    /// `Units.storageIntrinsic`).
    let measuredStorage = Units.storageIntrinsic
    /// The measured value whose number is its argument, as it is (see `Units.ofStorageIntrinsic`).
    let measuredOf = Units.ofStorageIntrinsic
    /// An array holding a list's elements, in order, each laid out flat in one block (see `Arrays`).
    let arrayOfList = prefix + "array_of_list"
    /// The elements an array holds, as a list, in order.
    let arrayToList = prefix + "array_to_list"
    /// How many elements an array holds.
    let arrayLength = prefix + "array_length"
    /// The element of an array at an index, which the standard library has checked is in range.
    let arrayGet = prefix + "array_get"
    /// A new array of a length (none for a length of 0 or less) whose elements are not yet written, and its element at an
    /// index written for the first time, which the array takes over: how the standard library makes an array in one
    /// block, writing each element once before anything reads the array. The standard library checks each index is in
    /// range.
    let arrayNew = prefix + "array_new"
    let arrayWrite = prefix + "array_write"
    /// What the standard library writes an array into in place when nothing else refers to it ("Functional but in
    /// place"). `arrayExclusive` takes the array over and gives it back if that was the only reference to it, and
    /// otherwise a copy, giving up its reference to the original. `arraySet` changes an element of an array so given,
    /// giving up the one it held, as `marraySet` does. `arrayTruncate` gives up the elements from an index on and makes
    /// that the array's length. The standard library checks each index is in range.
    let arrayExclusive = prefix + "array_exclusive"
    let arraySet = prefix + "array_set"
    let arrayTruncate = prefix + "array_truncate"
    /// How `array.map` writes into the array it maps, given by `arrayExclusive`: `arrayFits` says whether a function's
    /// results take as much room as an array's elements do, so they fit in its slots; `arrayTake` takes an element out of
    /// the array, leaving its slot to be written, `arrayReplace` writes another type's value there, and `arrayRetyped`
    /// takes the array over and gives it back as an array of what was written.
    let arrayFits = prefix + "array_fits"
    let arrayTake = prefix + "array_take"
    let arrayReplace = prefix + "array_replace"
    let arrayRetyped = prefix + "array_retyped"
    /// A new box holding a value (see `Boxes`), the value a box holds, and a box changed to hold another value, which
    /// gives up the one it held.
    let boxNew = prefix + "box_new"
    let boxGet = prefix + "box_get"
    let boxSet = prefix + "box_set"
    /// A new lazy value's cell holding a value (see `LazyCells`), the value it holds, and the cell changed to hold
    /// another, which gives up the one it held.
    let lazyNew = prefix + "lazy_new"
    let lazyGet = prefix + "lazy_get"
    let lazySet = prefix + "lazy_set"
    /// A new mutable array of a list's elements (see `MutableArrays`), its elements as a list, its length and its
    /// element at an index, as for an array, and its element at an index changed, which gives up the one it held. The
    /// standard library checks each index is in range.
    let marrayOfList = prefix + "marray_of_list"
    let marrayToList = prefix + "marray_to_list"
    let marrayLength = prefix + "marray_length"
    let marrayGet = prefix + "marray_get"
    let marraySet = prefix + "marray_set"
    /// A new mutable array of a length whose elements are not yet written, and its element at an index written for the
    /// first time, as `arrayNew` and `arrayWrite` are for an array: how the standard library makes a mutable array in
    /// one block.
    let marrayNew = prefix + "marray_new"
    let marrayWrite = prefix + "marray_write"
    /// The array a mutable array's box holds, as an array, with a reference of its own: how `MArray.toArray` hands the
    /// array over, when `isExclusive` says the box was the only reference to it, rather than copying it.
    let marrayHeld = prefix + "marray_held"
    /// The start and the end of a `memory` block, which is given the block's result. Each block running has a region,
    /// which every mutable object made while it is the innermost is on, and when it ends, its result is promoted onto the
    /// region of the block around it and the region drops what each object still on it holds and frees it (see
    /// `CoreIrRegions` in the backend).
    let regionEnter = prefix + "region_enter"
    let regionExit = prefix + "region_exit"
    /// The region of the innermost `memory` block running, an address.
    let regionCurrent = prefix + "region_current"
    /// Whether a value is held exclusively: it takes over a reference to the value and gives it up, and says whether that
    /// was the only one, as Lean's `isExclusive` does. A caller that holds the only reference can hand over what the value
    /// holds instead of copying it, as `MList.toList` does. The value is one that is always on the heap, such as a box.
    let isExclusive = prefix + "is_exclusive"
    /// A list's first cell changed in place to have another list as its tail, giving up the tail it had: how the standard
    /// library builds a list front to back, in cells nothing outside it can see yet.
    let listSetTail = prefix + "list_set_tail"
    /// Where a list's first cell keeps its tail, an address, and the list put there, which the cell takes over: how
    /// `list.build` puts a new cell at the end without holding the last one, so that nothing is counted for a value. The
    /// tail there before must be the empty list, since it isn't given up, and the cell must live until then. Filling it is
    /// given the region the list is built in (`regionCurrent`), which is where a mutable object the new cell holds goes.
    let listHole = prefix + "list_hole"
    let listFillHole = prefix + "list_fill_hole"
    /// A list's first cell changed in place to hold another element, giving up the one it held: how `MList.set` changes
    /// an element of cells only the `MList` holds.
    let listSetHead = prefix + "list_set_head"

    /// The array intrinsic a mutable array's is, since the backend holds the two the same way: a mutable array's
    /// elements are read as an array's are.
    let asArrayIntrinsic (name: string) =
        if name = marrayOfList then arrayOfList
        elif name = marrayToList then arrayToList
        elif name = marrayLength then arrayLength
        elif name = marrayGet then arrayGet
        elif name = marrayNew then arrayNew
        elif name = marrayWrite then arrayWrite
        else name

    /// Ends the program with an exit code. It never returns, so its result is `undefined`.
    let exit = prefix + "exit"

    /// Ends the program once it has written why it crashed, with a trap the runtime reports the stack of, given the
    /// message, which the runtime reads as data. It never returns, so its result is `undefined`.
    let crashed = prefix + "crashed"

    /// A host's access to linear memory (see `nanyx/host.memory`), at addresses that are `Int32`s. A new block of a number
    /// of bytes, from the allocator every object comes from, and the block given back.
    let memoryAllocate = prefix + "memory_allocate"
    let memoryFree = prefix + "memory_free"
    /// The byte (as an `Int32`, 0 to 255), the `Int32` and the `Int64` at an address, and each written there.
    let memoryReadByte = prefix + "memory_read_byte"
    let memoryWriteByte = prefix + "memory_write_byte"
    let memoryReadI32 = prefix + "memory_read_i32"
    let memoryWriteI32 = prefix + "memory_write_i32"
    let memoryReadI64 = prefix + "memory_read_i64"
    let memoryWriteI64 = prefix + "memory_write_i64"
    /// Where a string's bytes are, and how many there are, as `Int32`s.
    let stringAddress = prefix + "string_address"
    let stringByteLength = prefix + "string_byte_length"
    /// A new string holding a copy of the bytes at an address, as many as a length.
    let stringFromMemory = prefix + "string_from_memory"
    /// Does nothing but read a string, so that it is alive until then: its address may be in memory a foreign function
    /// reads, which reference counting does not follow.
    let keepAlive = prefix + "keep_alive"
    /// The address of the block the module sets aside for its host, all zero when the program starts.
    let hostState = prefix + "host_state"
    /// A value of any type as `dbg` writes it, for a host to show it (see `nanyx/host.memory`'s `shown`).
    let shown = prefix + "shown"

    /// The intrinsics that give back their argument as a value of another type, which the backend holds the same way.
    let reinterpretations : Set<string> = set [ mapOfStore; mapStore; setOfStore; setStore; measuredStorage; measuredOf ]

    /// The intrinsics of tasks, which `nanyx/async` is written on (see `TaskLowering` in the backend and
    /// `docs/src/content/deep-dives/async.md`). A task is known by its cell, a counted object of the type `() -> a`,
    /// which holds what it gives back once it has, and which nothing calls (see `WasmScheduler`).
    /// Starts a task that runs a function, in the innermost scope of the task running, and gives its cell. The task
    /// takes the function over.
    let taskStart = prefix + "task_start"
    /// Keeps the value the running task gives back, as a function of nothing that gives it, which it takes over.
    let taskFinish = prefix + "task_finish"
    /// Waits until the task of a cell has finished: a call that can stop.
    let taskWait = prefix + "task_wait"
    /// The value the finished task of a cell gave back, a reference of the caller's own: its function's value.
    let taskResult = prefix + "task_result"
    /// Opens a scope for the tasks the running task starts.
    let scopeEnter = prefix + "scope_enter"
    /// Waits until every task of the innermost scope has finished, then closes it: a call that can stop.
    let scopeExit = prefix + "scope_exit"
    /// Waits on the host: stops until the scheduler has made the host's wait, the function given, which takes a timeout
    /// in milliseconds (-1 for none), with the shortest timeout the tasks waiting on it gave (see `nanyx/host.async`).
    /// A call that can stop.
    let hostWait = prefix + "host_wait"
    /// Cancels the task of a cell, unless it has finished, and every task it started: each waiting call in them gives back `#cancelled`
    /// rather than waiting (see `nanyx/async`'s `race`).
    let taskCancel = prefix + "task_cancel"
    /// Whether the task running is cancelled.
    let taskCancelled = prefix + "task_cancelled"
    /// Whether the task of a cell has given back its value.
    let taskDone = prefix + "task_done"
    /// Waits until a task of the innermost scope has given back its value: a call that can stop.
    let scopeWaitAny = prefix + "scope_wait_any"

    /// The intrinsics of resuming handlers, which the prelude's `__handle` and `__resuming` functions are written on
    /// (see `WasmHandlers` in the backend and `docs/src/content/deep-dives/resuming-handlers.md`). A value crosses them
    /// as a function of nothing that gives it, so that the runtime holds a value of any type the same way. A
    /// continuation is a counted object of the type `(() -> r) -> (() -> answer)`, which nothing calls.
    /// Runs a block under a prompt of its own, which it is given, until it gives back its answer: a call that can
    /// stop, when the block stops for something other than a capture for its prompt. It takes the block over.
    let handle = prefix + "handle"
    /// Captures the continuation up to the block running under a prompt, which is given to the function, with whether
    /// the member resumes (1) or never does (0): a call that stops. It gives back what the continuation is resumed
    /// with, and takes the function over.
    let capture = prefix + "capture"
    /// Resumes a continuation with a value, which it takes over, and gives back the answer of the block it was captured
    /// in: a call that can stop, as `handle` can.
    let resume = prefix + "resume"
    /// Whether a continuation can still be resumed: it was captured by a member that resumes, and hasn't been.
    let resumable = prefix + "resumable"
    /// A capturing member's function of its arguments alone, as the value of the member's declared type that an
    /// instance is given: the backend lays a capturing member out as it is called (see `Resumes.calledAs`).
    let resuming = prefix + "resuming"

    /// The intrinsics that take over their operand at an index, among those of resuming handlers.
    let handlerTakesOver (name: string) (index: int) =
        name = handle || (name = capture && index = 2) || (name = resume && index = 1)

    /// The contexts a task's function requires, whatever they are.
    let private contextsVar = TyVar.ordinary (-4) (Some "k")
    /// A task's cell, which holds what it gives back, a value of the type `a` (see `taskStart`).
    let private taskCell = TyFunc(unitTy, element, [])

    /// The type of a value as a function of nothing that gives it, and a continuation that takes an `a` and gives an
    /// `answer`.
    let private given (ty: Ty) = TyFunc(unitTy, ty, [])
    let private answerVar = TyVar.ordinary (-5) (Some "answer")
    let private handlerContextsVar = TyVar.ordinary (-6) (Some "h")
    let private continuation = TyFunc(given element, given (TyVar answerVar), [ TyVar contextsVar ])

    let private keyVar = TyVar.ordinary (-2) (Some "k")
    let private valueVar = TyVar.ordinary (-3) (Some "v")
    let private store = Maps.storeOf (TyVar keyVar) (TyVar valueVar)
    let private map = Maps.ofTypes (TyVar keyVar) (TyVar valueVar)
    let private overEntries (ty: Ty) = { Quantified = set [ keyVar.Id; valueVar.Id ]; Type = ty; Symbol = None; ProvidedBy = None }

    /// Every intrinsic with its type scheme.
    let all : (string * TypeScheme) list =
        [ writeStderr, TypeEnv.mono (TyFunc(stringTy, unitTy, []))
          exit, TypeEnv.mono (TyFunc(intTy, Unifier.bottomType, []))
          crashed, TypeEnv.mono (TyFunc(TyPrimitive "string", Unifier.bottomType, []))
          memoryAllocate, TypeEnv.mono (TyFunc(i32Ty, i32Ty, []))
          memoryFree, TypeEnv.mono (TyFunc(i32Ty, unitTy, []))
          memoryReadByte, TypeEnv.mono (TyFunc(i32Ty, i32Ty, []))
          memoryWriteByte, TypeEnv.mono (TyFunc(tuple [ i32Ty; i32Ty ], unitTy, []))
          memoryReadI32, TypeEnv.mono (TyFunc(i32Ty, i32Ty, []))
          memoryWriteI32, TypeEnv.mono (TyFunc(tuple [ i32Ty; i32Ty ], unitTy, []))
          memoryReadI64, TypeEnv.mono (TyFunc(i32Ty, intTy, []))
          memoryWriteI64, TypeEnv.mono (TyFunc(tuple [ i32Ty; intTy ], unitTy, []))
          stringAddress, TypeEnv.mono (TyFunc(stringTy, i32Ty, []))
          stringByteLength, TypeEnv.mono (TyFunc(stringTy, i32Ty, []))
          stringFromMemory, TypeEnv.mono (TyFunc(tuple [ i32Ty; i32Ty ], stringTy, []))
          keepAlive, TypeEnv.mono (TyFunc(stringTy, unitTy, []))
          hostState, TypeEnv.mono (TyFunc(unitTy, i32Ty, []))
          shown, { Quantified = set [ elementVar.Id ]; Type = TyFunc(element, stringTy, []); Symbol = None; ProvidedBy = None }
          stringLength, TypeEnv.mono (TyFunc(stringTy, intTy, []))
          stringByteAt, TypeEnv.mono (TyFunc(tuple [ stringTy; intTy ], intTy, []))
          stringSlice, TypeEnv.mono (TyFunc(tuple [ stringTy; intTy; intTy ], stringTy, []))
          stringFromByte, TypeEnv.mono (TyFunc(intTy, stringTy, []))
          stringFromBytes, TypeEnv.mono (TyFunc(Arrays.ofType (SizedInteger.ty SizedInteger.UInt8), stringTy, []))
          stringJoin, TypeEnv.mono (TyFunc(tuple [ listOf stringTy; stringTy ], stringTy, []))
          stringShiftBytes, TypeEnv.mono (TyFunc(tuple [ stringTy; intTy; intTy; intTy ], stringTy, []))
          stringIndexBetween, TypeEnv.mono (TyFunc(tuple [ stringTy; stringTy; intTy; intTy ], intTy, []))
          stringNew, TypeEnv.mono (TyFunc(intTy, stringTy, []))
          stringWrite, TypeEnv.mono (TyFunc(tuple [ stringTy; intTy; stringTy; intTy; intTy ], unitTy, []))
          floatSqrt, TypeEnv.mono (TyFunc(floatTy, floatTy, []))
          floatFloor, TypeEnv.mono (TyFunc(floatTy, floatTy, []))
          floatCeil, TypeEnv.mono (TyFunc(floatTy, floatTy, []))
          floatTrunc, TypeEnv.mono (TyFunc(floatTy, floatTy, []))
          floatToInt, TypeEnv.mono (TyFunc(floatTy, intTy, []))
          powerOfFive, TypeEnv.mono (TyFunc(intTy, intTy, []))
          floatFromBits, TypeEnv.mono (TyFunc(intTy, floatTy, []))
          intToFloat, TypeEnv.mono (TyFunc(intTy, floatTy, []))
          fromInt, { Quantified = set [ elementVar.Id ]; Type = TyFunc(intTy, element, []); Symbol = None; ProvidedBy = None }
          wrappingAdd, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; element ], element, []); Symbol = None; ProvidedBy = None }
          wrappingSub, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; element ], element, []); Symbol = None; ProvidedBy = None }
          wrappingMul, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; element ], element, []); Symbol = None; ProvidedBy = None }
          bitAnd, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; element ], element, []); Symbol = None; ProvidedBy = None }
          bitOr, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; element ], element, []); Symbol = None; ProvidedBy = None }
          bitXor, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; element ], element, []); Symbol = None; ProvidedBy = None }
          bitNot, { Quantified = set [ elementVar.Id ]; Type = TyFunc(element, element, []); Symbol = None; ProvidedBy = None }
          shiftLeft, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; intTy ], element, []); Symbol = None; ProvidedBy = None }
          shiftRight, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; intTy ], element, []); Symbol = None; ProvidedBy = None }
          shiftRightUnsigned, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; intTy ], element, []); Symbol = None; ProvidedBy = None }
          rotateLeft, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; intTy ], element, []); Symbol = None; ProvidedBy = None }
          rotateRight, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; intTy ], element, []); Symbol = None; ProvidedBy = None }
          intCast, { Quantified = set [ elementVar.Id; valueVar.Id ]; Type = TyFunc(element, TyVar valueVar, []); Symbol = None; ProvidedBy = None }
          toFloat, { Quantified = set [ elementVar.Id; valueVar.Id ]; Type = TyFunc(element, TyVar valueVar, []); Symbol = None; ProvidedBy = None }
          mapOfStore, overEntries (TyFunc(store, map, []))
          mapStore, overEntries (TyFunc(map, store, []))
          setOfStore, { Quantified = set [ elementVar.Id ]; Type = TyFunc(Sets.storeOf element, Sets.ofType element, []); Symbol = None; ProvidedBy = None }
          setStore, { Quantified = set [ elementVar.Id ]; Type = TyFunc(Sets.ofType element, Sets.storeOf element, []); Symbol = None; ProvidedBy = None }
          arrayOfList, { Quantified = set [ elementVar.Id ]; Type = TyFunc(listOf element, Arrays.ofType element, []); Symbol = None; ProvidedBy = None }
          arrayToList, { Quantified = set [ elementVar.Id ]; Type = TyFunc(Arrays.ofType element, listOf element, []); Symbol = None; ProvidedBy = None }
          arrayLength, { Quantified = set [ elementVar.Id ]; Type = TyFunc(Arrays.ofType element, intTy, []); Symbol = None; ProvidedBy = None }
          arrayGet, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ Arrays.ofType element; intTy ], element, []); Symbol = None; ProvidedBy = None }
          boxNew, { Quantified = set [ elementVar.Id ]; Type = TyFunc(element, Boxes.ofType element, []); Symbol = None; ProvidedBy = None }
          boxGet, { Quantified = set [ elementVar.Id ]; Type = TyFunc(Boxes.ofType element, element, []); Symbol = None; ProvidedBy = None }
          boxSet, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ Boxes.ofType element; element ], unitTy, []); Symbol = None; ProvidedBy = None }
          lazyNew, { Quantified = set [ elementVar.Id ]; Type = TyFunc(element, LazyCells.ofType element, []); Symbol = None; ProvidedBy = None }
          lazyGet, { Quantified = set [ elementVar.Id ]; Type = TyFunc(LazyCells.ofType element, element, []); Symbol = None; ProvidedBy = None }
          lazySet, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ LazyCells.ofType element; element ], unitTy, []); Symbol = None; ProvidedBy = None }
          marrayOfList, { Quantified = set [ elementVar.Id ]; Type = TyFunc(listOf element, MutableArrays.ofType element, []); Symbol = None; ProvidedBy = None }
          marrayToList, { Quantified = set [ elementVar.Id ]; Type = TyFunc(MutableArrays.ofType element, listOf element, []); Symbol = None; ProvidedBy = None }
          marrayLength, { Quantified = set [ elementVar.Id ]; Type = TyFunc(MutableArrays.ofType element, intTy, []); Symbol = None; ProvidedBy = None }
          marrayGet, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ MutableArrays.ofType element; intTy ], element, []); Symbol = None; ProvidedBy = None }
          marraySet, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ MutableArrays.ofType element; intTy; element ], unitTy, []); Symbol = None; ProvidedBy = None }
          marrayNew, { Quantified = set [ elementVar.Id ]; Type = TyFunc(intTy, MutableArrays.ofType element, []); Symbol = None; ProvidedBy = None }
          marrayWrite, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ MutableArrays.ofType element; intTy; element ], unitTy, []); Symbol = None; ProvidedBy = None }
          marrayHeld, { Quantified = set [ elementVar.Id ]; Type = TyFunc(MutableArrays.ofType element, Arrays.ofType element, []); Symbol = None; ProvidedBy = None }
          arrayNew, { Quantified = set [ elementVar.Id ]; Type = TyFunc(intTy, Arrays.ofType element, []); Symbol = None; ProvidedBy = None }
          arrayWrite, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ Arrays.ofType element; intTy; element ], unitTy, []); Symbol = None; ProvidedBy = None }
          arrayExclusive, { Quantified = set [ elementVar.Id ]; Type = TyFunc(Arrays.ofType element, Arrays.ofType element, []); Symbol = None; ProvidedBy = None }
          arraySet, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ Arrays.ofType element; intTy; element ], unitTy, []); Symbol = None; ProvidedBy = None }
          arrayTruncate, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ Arrays.ofType element; intTy ], unitTy, []); Symbol = None; ProvidedBy = None }
          arrayFits,
          { Quantified = set [ elementVar.Id; valueVar.Id; contextsVar.Id ]
            Type = TyFunc(tuple [ Arrays.ofType element; TyFunc(element, TyVar valueVar, [ TyVar contextsVar ]) ], TyPrimitive "bool", [])
            Symbol = None
            ProvidedBy = None }
          arrayTake, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ Arrays.ofType element; intTy ], element, []); Symbol = None; ProvidedBy = None }
          arrayReplace, { Quantified = set [ elementVar.Id; valueVar.Id ]; Type = TyFunc(tuple [ Arrays.ofType element; intTy; TyVar valueVar ], unitTy, []); Symbol = None; ProvidedBy = None }
          arrayRetyped, { Quantified = set [ elementVar.Id; valueVar.Id ]; Type = TyFunc(Arrays.ofType element, Arrays.ofType (TyVar valueVar), []); Symbol = None; ProvidedBy = None }
          regionEnter, TypeEnv.mono (TyFunc(unitTy, unitTy, []))
          regionCurrent, TypeEnv.mono (TyFunc(unitTy, i32Ty, []))
          taskStart, { Quantified = set [ contextsVar.Id; elementVar.Id ]; Type = TyFunc(TyFunc(unitTy, unitTy, [ TyVar contextsVar ]), taskCell, []); Symbol = None; ProvidedBy = None }
          taskFinish, { Quantified = set [ elementVar.Id ]; Type = TyFunc(TyFunc(unitTy, element, []), unitTy, []); Symbol = None; ProvidedBy = None }
          taskWait, { Quantified = set [ elementVar.Id ]; Type = TyFunc(taskCell, unitTy, []); Symbol = None; ProvidedBy = None }
          taskResult, { Quantified = set [ elementVar.Id ]; Type = TyFunc(taskCell, element, []); Symbol = None; ProvidedBy = None }
          scopeEnter, TypeEnv.mono (TyFunc(unitTy, unitTy, []))
          scopeExit, TypeEnv.mono (TyFunc(unitTy, unitTy, []))
          taskCancel, { Quantified = set [ elementVar.Id ]; Type = TyFunc(taskCell, unitTy, []); Symbol = None; ProvidedBy = None }
          taskCancelled, TypeEnv.mono (TyFunc(unitTy, TyPrimitive "bool", []))
          taskDone, { Quantified = set [ elementVar.Id ]; Type = TyFunc(taskCell, TyPrimitive "bool", []); Symbol = None; ProvidedBy = None }
          scopeWaitAny, TypeEnv.mono (TyFunc(unitTy, unitTy, []))
          hostWait, { Quantified = set [ contextsVar.Id ]; Type = TyFunc(tuple [ TyFunc(i32Ty, unitTy, [ TyVar contextsVar ]); i32Ty ], unitTy, []); Symbol = None; ProvidedBy = None }
          handle,
          { Quantified = set [ answerVar.Id; contextsVar.Id ]
            Type = TyFunc(TyFunc(intTy, given (TyVar answerVar), [ TyVar contextsVar ]), given (TyVar answerVar), [])
            Symbol = None
            ProvidedBy = None }
          capture,
          { Quantified = set [ elementVar.Id; answerVar.Id; contextsVar.Id; handlerContextsVar.Id ]
            Type = TyFunc(tuple [ intTy; intTy; TyFunc(continuation, given (TyVar answerVar), [ TyVar handlerContextsVar ]) ], given element, [])
            Symbol = None
            ProvidedBy = None }
          resume,
          { Quantified = set [ elementVar.Id; answerVar.Id; contextsVar.Id ]
            Type = TyFunc(tuple [ continuation; given element ], given (TyVar answerVar), [])
            Symbol = None
            ProvidedBy = None }
          resumable, { Quantified = set [ elementVar.Id; answerVar.Id; contextsVar.Id ]; Type = TyFunc(continuation, TyPrimitive "bool", []); Symbol = None; ProvidedBy = None }
          resuming, { Quantified = set [ elementVar.Id; valueVar.Id ]; Type = TyFunc(element, TyVar valueVar, []); Symbol = None; ProvidedBy = None }
          regionExit, { Quantified = set [ elementVar.Id ]; Type = TyFunc(element, unitTy, []); Symbol = None; ProvidedBy = None }
          isExclusive, { Quantified = set [ elementVar.Id ]; Type = TyFunc(element, TyPrimitive "bool", []); Symbol = None; ProvidedBy = None }
          listSetTail, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ listOf element; listOf element ], unitTy, []); Symbol = None; ProvidedBy = None }
          listHole, { Quantified = set [ elementVar.Id ]; Type = TyFunc(listOf element, i32Ty, []); Symbol = None; ProvidedBy = None }
          listFillHole, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ i32Ty; i32Ty; listOf element ], unitTy, []); Symbol = None; ProvidedBy = None }
          listSetHead, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ listOf element; element ], unitTy, []); Symbol = None; ProvidedBy = None }
          listCons, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; listOf element ], listOf element, []); Symbol = None; ProvidedBy = None }
          compare, { Quantified = set [ elementVar.Id ]; Type = TyFunc(tuple [ element; element ], intTy, []); Symbol = None; ProvidedBy = None }
          hash, { Quantified = set [ elementVar.Id ]; Type = TyFunc(element, intTy, []); Symbol = None; ProvidedBy = None } ]

    let names : Set<string> = all |> List.map fst |> Set.ofList

    let isIntrinsic (name: string) = names.Contains name

    /// The intrinsics that yield unit, so the backend knows to push a unit value after calling them.
    let returnsUnit (name: string) =
        all
        |> List.exists (fun (intrinsicName, scheme) ->
            intrinsicName = name
            && (match scheme.Type with
                | TyFunc(_, TyPrimitive "unit", _) -> true
                | _ -> false))

    /// The type environment a standard-library module is checked in.
    let typeEnv : TypeEnv =
        all |> List.fold (fun env (name, scheme) -> TypeEnv.extend name scheme env) TypeEnv.empty

/// The standard library: an ordinary package named `nanyx`, written in Nanyx (stdlib/nanyx/*.nyx at the
/// repository root) and embedded in the compiler assembly, so it is versioned with the compiler and the
/// published binary needs no files next to it. `import nanyx/<module>` reads the module's source from the
/// embedded resource "nanyx/<module>.nyx" and compiles it together with the importing program.
module StandardLibrary =
    let packageName = "nanyx"

    /// The prefix of an import path that refers to the standard library, e.g. `import nanyx/string`.
    let importPrefix = packageName + "/"

    /// The name of the standard-library module an import refers to (`string` for `nanyx/string`), if any.
    let tryModuleName (item: ImportItem) : string option =
        match item.Source with
        | ModuleImport name when name.StartsWith importPrefix -> Some (name.Substring importPrefix.Length)
        | _ -> None

    /// The module every other module imports without saying so (`nanyx/prelude`): what is in scope with no imports.
    let preludeModuleName = ModuleOrigin.preludeName

    /// The one name of the prelude's `definition`, which a program that imports the prelude knows it by:
    /// `nanyx/prelude:Map.toList`. The prelude itself knows it as it writes it.
    let preludeDefinition (definition: string) = Nanyx.Name.text (Nanyx.Name.ofDefinition packageName preludeModuleName definition)

    /// The name `definition`, which the compiler calls unasked, is known by where `defined` says what is defined: as
    /// it is written if that is defined, as it is in the prelude itself, and by its one name in the prelude if not.
    let known (defined: string -> bool) (definition: string) = if defined definition then definition else preludeDefinition definition

    /// The name of a module's embedded resource, which is the file its declarations' spans name: `nanyx/list.nyx`.
    let resourceName (moduleName: string) = $"{packageName}/{moduleName}.nyx"

    let private assembly = Assembly.GetExecutingAssembly()

    /// The text of each of the library's files read so far, by resource name: the library is embedded, so it never
    /// changes while the process runs, and the editor asks for a file's text for every doc comment it shows.
    let private loaded = System.Collections.Concurrent.ConcurrentDictionary<string, string option>()

    /// The text of the library's file `name` (its resource name, as `nanyx/list.nyx`), if it has one. It is read once
    /// per process.
    let tryLoadFile (name: string) : string option =
        loaded.GetOrAdd(name, fun name ->
            use stream = assembly.GetManifestResourceStream name
            if isNull stream then
                None
            else
                use reader = new StreamReader(stream)
                Some (reader.ReadToEnd()))

    /// A file's module declaration, `module list`, `export module collections` or `@partial module list`: the first line
    /// that is one, with the module's name and whether it is exported.
    let private declaration = Regex(@"^(@partial\s+)?(?<export>export\s+)?module\s+(?<name>[A-Za-z_][A-Za-z0-9_.]*)\s*$", RegexOptions.Multiline)

    /// The library's files, each as its resource name with the module it declares. A module is in the file named
    /// for it (`nanyx/list.nyx`), and may have more files, each starting `@partial module list`.
    let private files : Lazy<(string * string) list> =
        lazy
            (assembly.GetManifestResourceNames()
             |> Array.filter (fun name -> name.StartsWith importPrefix && name.EndsWith ".nyx")
             |> Array.sort
             |> Array.toList
             |> List.map (fun name ->
                 let fileName = name.Substring(importPrefix.Length, name.Length - importPrefix.Length - ".nyx".Length)
                 let declared = tryLoadFile name |> Option.map declaration.Match |> Option.filter _.Success
                 name, declared |> Option.map (fun m -> m.Groups["name"].Value) |> Option.defaultValue fileName))

    /// The library's modules declared `export module`: its public modules, which a program imports. The others are its
    /// source modules, which the public ones re-export.
    let private exported : Lazy<Set<string>> =
        lazy
            (files.Value
             |> List.choose (fun (name, moduleName) ->
                 tryLoadFile name
                 |> Option.map declaration.Match
                 |> Option.filter (fun m -> m.Success && m.Groups["export"].Success)
                 |> Option.map (fun _ -> moduleName))
             |> Set.ofList)

    /// The modules the library ships that a program imports by name, in alphabetical order. The prelude is left
    /// out, since it is imported automatically.
    let moduleNames : string list =
        files.Value |> List.map snd |> List.distinct |> List.filter (fun name -> name <> preludeModuleName) |> List.sort

    /// Whether `moduleName` is one of the library's public modules, declared `export module`.
    let isPublic (moduleName: string) = exported.Value.Contains moduleName

    /// The library's public modules, in alphabetical order: those a program imports (see `isPublic`).
    let publicModuleNames : string list = moduleNames |> List.filter isPublic

    /// Whether a module outside the library may import `moduleName`: a public module, or the prelude, which every
    /// module imports anyway. The rest are the library's own, re-exported by a public module (see `publicModuleOf`).
    let isImportable (moduleName: string) = isPublic moduleName || moduleName = preludeModuleName

    /// Whether `file` holds one of the library's own modules: the file an imported one is checked as
    /// (`nanyx/list.nyx`), or a file of its source on disk (`stdlib/nanyx/list.nyx`), as a checkout or the editor has it.
    let isModuleFile (file: string) =
        not (System.String.IsNullOrEmpty file)
        && Path.GetExtension file = ".nyx"
        && Path.GetFileName(Path.GetDirectoryName file) = packageName
        && files.Value |> List.exists (fun (name, _) -> name = importPrefix + Path.GetFileName file)

    /// The module the library's file `name` (its resource name, as `nanyx/prelude-lists.nyx`) declares, if it has one.
    let tryModuleOfFile (name: string) : string option =
        files.Value |> List.tryFind (fun (file, _) -> file = name) |> Option.map snd

    /// The source of a standard-library module, or None when the library has no module of that name.
    let tryLoadSource (moduleName: string) : string option =
        tryLoadFile (resourceName moduleName)

    /// The resource names of every file of the module `moduleName`: `nanyx/prelude.nyx`, `nanyx/prelude-lists.nyx`, ...
    let moduleFiles (moduleName: string) : string list =
        files.Value |> List.filter (fun (_, declared) -> declared = moduleName) |> List.map fst

    /// The module's files other than the one named for it, each as its resource name and its source.
    let otherFragments (moduleName: string) : (string * string) list =
        files.Value
        |> List.filter (fun (name, declared) -> declared = moduleName && name <> resourceName moduleName)
        |> List.choose (fun (name, _) -> tryLoadFile name |> Option.map (fun source -> name, source))

    /// Every file of a standard-library module, the one named for it first, each as its resource name and its source.
    let moduleSources (moduleName: string) : (string * string) list =
        (tryLoadSource moduleName |> Option.map (fun source -> resourceName moduleName, source) |> Option.toList)
        @ otherFragments moduleName

    /// The library's modules that the module `moduleName` re-exports, in the order its files do, each with the names it
    /// selects, or none when it re-exports the module whole: `stack, None` for a facade's `export nanyx/stack`, and
    /// `prelude, Some ["list"; ...]` for `export nanyx/prelude (list, ...)`. Read from the module's sources.
    let reExportsOf (moduleName: string) : (string * string list option) list =
        moduleSources moduleName
        |> List.collect (fun (file, source) ->
            match Api.parseModuleFile file source with
            | Ok items ->
                items
                |> List.choose (function
                    | Kind (ReExport { Source = ModuleImport path; Selection = selection }) when path.StartsWith importPrefix ->
                        Some (path.Substring importPrefix.Length, selection |> Option.map (List.map fst))
                    | _ -> None)
            | Error _ -> [])

    /// The public module that re-exports each of the library's other modules whole, by that module's name: the
    /// facades' `export nanyx/stack` (see `reExportsOf`).
    let private reExporters : Lazy<Map<string, string>> =
        lazy
            (publicModuleNames
             |> List.collect (fun publicModule ->
                 reExportsOf publicModule
                 |> List.choose (fun (reExported, selection) -> if selection.IsNone then Some (reExported, publicModule) else None))
             |> Map.ofList)

    /// The public module a program imports the library's module `moduleName` through: the module itself, if it is
    /// public, or else the public module that re-exports it (`nanyx/collections` for `stack`). None for the prelude,
    /// which every module imports, and for a module no public one re-exports.
    let publicModuleOf (moduleName: string) : string option =
        if isPublic moduleName then Some moduleName else reExporters.Value |> Map.tryFind moduleName

    /// `exports`, the modules that export each name by their import paths, with each of the library's modules replaced
    /// by the public module a program imports it through (see `publicModuleOf`): `nanyx/collections` for `nanyx/stack`.
    /// A path that is not the library's, as a package's, stays; a module no public one re-exports is left out.
    let publicImportPaths (exports: Map<string, string list>) : Map<string, string list> =
        let publicPath (path: string) =
            if path.StartsWith importPrefix then
                publicModuleOf (path.Substring importPrefix.Length) |> Option.map ((+) importPrefix)
            else
                Some path
        exports
        |> Map.map (fun _ paths -> paths |> List.choose publicPath |> List.distinct)
        |> Map.filter (fun _ paths -> not paths.IsEmpty)

/// The names the standard library keeps for itself: those that start with `__`, as the helpers syntax is desugared to
/// (`__equals` for `==`, `__pow` for `**`, `__interpolate` for a hole in a string). The intrinsics (see `Intrinsics`)
/// start with it too, but are never in scope outside the standard library to begin with.
module ReservedNames =
    let prefix = "__"

    /// Whether the editor keeps `name`, declared at `declaration`, out of sight in the module being edited: a reserved
    /// name the standard library declares, which completion never offers, the info view never lists, and hover, go to
    /// definition and doc comment links never lead to. A module's own declarations are never hidden from it, so a
    /// standard-library file being edited still sees its own.
    let isHiddenName (name: string) (declaration: SourceSpan) =
        name.StartsWith prefix && declaration.File.StartsWith StandardLibrary.importPrefix

    /// `isHiddenName` for a symbol's name and declaration.
    let isHidden (symbol: Symbol) = isHiddenName symbol.Name symbol.Declaration
