---
title: encoding
description: Bytes written as hexadecimal and base64, and read back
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

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Bytes written as text, and read back: in hexadecimal, two digits a byte, and in base64, four
characters to three bytes, as RFC 4648 defines them.

Text is how bytes go where only text can: a hash in a log or a file name, a key in a setting, an
image in JSON, a token in a URL. [`toHex`](#tohex), [`toBase64`](#tobase64) and [`toBase64Url`](#tobase64url) write an
`Array(UInt8)`, and [`fromHex`](#fromhex), [`fromBase64`](#frombase64) and [`fromBase64Url`](#frombase64url) read one, or say that the text
isn't what they read. To write a string's own bytes, go through `string.toUtf8`.

The readers take only what the encoding allows: no spaces or line breaks, no character from another
alphabet, and no bits left over at the end. So two different base64 texts, padding aside, never read
as the same bytes.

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

<!-- End of the generated reference. -->
