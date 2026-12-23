namespace Nanyx.Engine

#nowarn "9" // A hash is written to this function's own stack, and read from there.

open System
open System.Buffers
open System.Buffers.Binary
open System.Security.Cryptography
open System.Text
open Microsoft.FSharp.NativeInterop

/// A hash that stands for a value: two values with one fingerprint are taken to be the same value (see The
/// compiler's architecture, in the docs' Work in progress section). It is the first 128 bits of the SHA-256 of the
/// value's bytes.
[<Struct>]
type Fingerprint =
    { High: uint64
      Low: uint64 }

    /// The fingerprint in hexadecimal, 32 digits: what a file of the store is named by.
    override this.ToString() = $"{this.High:x16}{this.Low:x16}"

module Fingerprint =
    /// How many bytes a fingerprint is.
    let size = 16

    /// The fingerprint of `bytes`.
    let ofBytes (bytes: ReadOnlySpan<byte>) : Fingerprint =
        let hash = Span<byte>(NativePtr.toVoidPtr (NativePtr.stackalloc<byte> SHA256.HashSizeInBytes), SHA256.HashSizeInBytes)
        SHA256.HashData(bytes, hash) |> ignore
        { High = BinaryPrimitives.ReadUInt64LittleEndian(Span.op_Implicit (hash.Slice(0, 8)))
          Low = BinaryPrimitives.ReadUInt64LittleEndian(Span.op_Implicit (hash.Slice(8, 8))) }

    /// The fingerprint of `text`, by its UTF-8 bytes.
    let ofText (text: string) : Fingerprint = ofBytes (ReadOnlySpan(Encoding.UTF8.GetBytes text))

    /// `fingerprint` as its 16 bytes.
    let toBytes (fingerprint: Fingerprint) : byte array =
        let bytes = Array.zeroCreate size
        BinaryPrimitives.WriteUInt64LittleEndian(Span(bytes, 0, 8), fingerprint.High)
        BinaryPrimitives.WriteUInt64LittleEndian(Span(bytes, 8, 8), fingerprint.Low)
        bytes

    /// The fingerprint of `parts` in their order: of a value that is made of them. The same parts in another order
    /// have another fingerprint, and so do more or fewer of them.
    let ofParts (parts: Fingerprint seq) : Fingerprint =
        let parts = match parts with :? (Fingerprint array) as given -> given | _ -> Array.ofSeq parts
        let length = parts.Length * size
        let bytes = ArrayPool<byte>.Shared.Rent length
        try
            for index in 0 .. parts.Length - 1 do
                BinaryPrimitives.WriteUInt64LittleEndian(Span(bytes, index * size, 8), parts[index].High)
                BinaryPrimitives.WriteUInt64LittleEndian(Span(bytes, index * size + 8, 8), parts[index].Low)
            ofBytes (ReadOnlySpan(bytes, 0, length))
        finally
            ArrayPool<byte>.Shared.Return bytes