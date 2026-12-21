namespace Nanyx.Engine

open System
open System.Security.Cryptography
open System.Text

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
        let hash = SHA256.HashData bytes
        { High = BitConverter.ToUInt64(hash, 0)
          Low = BitConverter.ToUInt64(hash, 8) }

    /// The fingerprint of `text`, by its UTF-8 bytes.
    let ofText (text: string) : Fingerprint = ofBytes (ReadOnlySpan(Encoding.UTF8.GetBytes text))

    /// `fingerprint` as its 16 bytes.
    let toBytes (fingerprint: Fingerprint) : byte array =
        Array.append (BitConverter.GetBytes fingerprint.High) (BitConverter.GetBytes fingerprint.Low)

    /// The fingerprint of `parts` in their order: of a value that is made of them. The same parts in another order
    /// have another fingerprint, and so do more or fewer of them.
    let ofParts (parts: Fingerprint seq) : Fingerprint =
        ofBytes (ReadOnlySpan(parts |> Seq.collect toBytes |> Array.ofSeq))
