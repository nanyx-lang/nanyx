---
title: encoding
description: Bytes written as hexadecimal and base64, integers written as bytes, and each read back
order: 12.61
---

Bytes, an `Array(UInt8)`, go into text such as JSON, a URL or a log as hexadecimal or base64. `string.toUtf8` and
`string.fromUtf8` turn a string into its bytes and back:

```nanyx
import nanyx/encoding as encoding

def written = "Hello, Nanyx!" \string.toUtf8 \encoding.toBase64
println(written)

match encoding.fromBase64(written)
  | #some(bytes) -> println(string.fromUtf8(bytes) ?? "not text")
  | #invalidBase64 -> println("not base64")

-- SGVsbG8sIE5hbnl4IQ==
-- Hello, Nanyx!
```

It writes an integer as bytes too, as file formats and network protocols do, the high byte first or the low one:

```nanyx
import nanyx/encoding as encoding

def header = encoding.toBigEndian(80000, 4)
println(header, encoding.bigEndianAt(header, 0, 4))
-- ([0, 1, 56, 128], #some(80000))
```

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Bytes written as text, and read back: in hexadecimal, two digits a byte, and in base64, four
characters to three bytes, as RFC 4648 defines them; and integers written as bytes, and read back.

Text is how bytes go where only text can: a hash in a log or a file name, a key in a setting, an
image in JSON, a token in a URL. [`toHex`](#tohex), [`toBase64`](#tobase64) and [`toBase64Url`](#tobase64url) write an
`Array(UInt8)`, and [`fromHex`](#fromhex), [`fromBase64`](#frombase64) and [`fromBase64Url`](#frombase64url) read one, or say that the text
isn't what they read. To write a string's own bytes, go through `string.toUtf8`.

The readers take only what the encoding allows: no spaces or line breaks, no character from another
alphabet, and no bits left over at the end. So two different base64 texts, padding aside, never read
as the same bytes.

A file format or a network protocol writes an integer as a fixed number of bytes, the high one first,
which is big-endian, or the low one first, little-endian. [`toBigEndian`](#tobigendian) and [`toLittleEndian`](#tolittleendian) write
one, and [`bigEndianAt`](#bigendianat), [`signedBigEndianAt`](#signedbigendianat), [`littleEndianAt`](#littleendianat) and [`signedLittleEndianAt`](#signedlittleendianat) read one
from a place in an array.

Import it with `import nanyx/encoding as encoding` to call `encoding.toHex(bytes)` as the docs do.

## `toHex`

```nanyx fragment
def toHex: array(UInt8) -> string
```

`bytes` in hexadecimal, two lowercase digits a byte.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.toHex(Array[0, 15, 255]) == "000fff")
```

## `fromHex`

```nanyx fragment
def fromHex: string -> #some(array(UInt8)) | #invalidHex
```

The bytes `text` writes in hexadecimal, two digits a byte, in either case, or `#invalidHex` when it
holds anything else or an odd number of digits.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.fromHex("000fFF") == #some(Array[0, 15, 255]))
assert(encoding.fromHex("abc") == #invalidHex)
assert(encoding.fromHex("0x10") == #invalidHex)
```

## `toBase64`

```nanyx fragment
def toBase64: array(UInt8) -> string
```

`bytes` in base64, with `=` padding to a multiple of four characters.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.toBase64(string.toUtf8("hello")) == "aGVsbG8=")
```

## `toBase64Url`

```nanyx fragment
def toBase64Url: array(UInt8) -> string
```

`bytes` in the base64 that is safe in a URL and a file name, as a JSON Web Token writes it: `-` and
`_` in place of `+` and `/`, and no padding.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.toBase64(Array[251, 255]) == "+/8=")
assert(encoding.toBase64Url(Array[251, 255]) == "-_8")
```

## `fromBase64`

```nanyx fragment
def fromBase64: string -> #some(array(UInt8)) | #invalidBase64
```

The bytes `text` writes in base64, with its `=` padding, or `#invalidBase64` when it isn't base64.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.fromBase64("aGVsbG8=") == #some(string.toUtf8("hello")))
assert(encoding.fromBase64("aGVsbG8") == #invalidBase64)
assert(encoding.fromBase64("aGVs bG8=") == #invalidBase64)
```

## `fromBase64Url`

```nanyx fragment
def fromBase64Url: string -> #some(array(UInt8)) | #invalidBase64
```

The bytes `text` writes in the base64 [`toBase64Url`](#tobase64url) writes, or `#invalidBase64`. It may be padded
with `=`, as some programs write it, or not.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.fromBase64Url("-_8") == #some(Array[251, 255]))
assert(encoding.fromBase64Url("-_8=") == #some(Array[251, 255]))
assert(encoding.fromBase64Url("+/8=") == #invalidBase64)
```

## `toBigEndian`

```nanyx fragment
def toBigEndian: int, int -> array(UInt8)
```

The low `size` bytes of `n`, from 1 to 8, the high one first. A negative `n` is written in two's
complement, and one that needs more than `size` bytes loses its high ones. A size that isn't from 1
to 8 stops the program, as [`crash`](prelude#crash) does.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.toBigEndian(258, 4) == Array[0, 0, 1, 2])
assert(encoding.toBigEndian(-1, 2) == Array[255, 255])
```

## `toLittleEndian`

```nanyx fragment
def toLittleEndian: int, int -> array(UInt8)
```

The low `size` bytes of `n`, as [`toBigEndian`](#tobigendian) gives them, but the low one first.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.toLittleEndian(258, 4) == Array[2, 1, 0, 0])
```

## `bigEndianAt`

```nanyx fragment
def bigEndianAt: array(UInt8), int, int -> #some(int) | #notFound
```

The unsigned integer that the `size` bytes at `at` of `bytes` write, from 1 to 8 of them, the high
one first, or `#notFound` when `bytes` doesn't have them all. One of 8 bytes that is 2⁶³ or more
doesn't fit an `int`, and is given as the negative one of the same bits. A size that isn't from 1 to 8
stops the program, as [`crash`](prelude#crash) does.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.bigEndianAt(Array[9, 1, 2], 1, 2) == #some(258))
assert(encoding.bigEndianAt(Array[9, 1, 2], 2, 2) == #notFound)
```

## `signedBigEndianAt`

```nanyx fragment
def signedBigEndianAt: array(UInt8), int, int -> #some(int) | #notFound
```

The signed integer, in two's complement, that the `size` bytes at `at` of `bytes` write, as
[`bigEndianAt`](#bigendianat) gives the unsigned one.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.signedBigEndianAt(Array[255, 254], 0, 2) == #some(-2))
```

## `littleEndianAt`

```nanyx fragment
def littleEndianAt: array(UInt8), int, int -> #some(int) | #notFound
```

The unsigned integer that the `size` bytes at `at` of `bytes` write, as [`bigEndianAt`](#bigendianat) gives it, but
the low one first.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.littleEndianAt(Array[9, 1, 2], 1, 2) == #some(513))
```

## `signedLittleEndianAt`

```nanyx fragment
def signedLittleEndianAt: array(UInt8), int, int -> #some(int) | #notFound
```

The signed integer, in two's complement, that the `size` bytes at `at` of `bytes` write, as
[`littleEndianAt`](#littleendianat) gives the unsigned one.

```nanyx test
import nanyx/encoding as encoding

assert(encoding.signedLittleEndianAt(Array[254, 255], 0, 2) == #some(-2))
```

<!-- End of the generated reference. -->
