---
title: crypto
description: SHA-256 digests, HMAC codes and keys derived from passwords with PBKDF2
order: 12.62
---

A server that gives a browser a value to send back, such as who is signed in, signs it, so that it can tell its own from
one that was made up or changed:

```nanyx
import (
  nanyx/crypto as crypto
  nanyx/encoding as encoding
)

def key = string.toUtf8("a secret only the server knows")

def codeOf: string -> Array(UInt8) = { text ->
  crypto.hmacSha256(key, string.toUtf8(text))
}

def sign: string -> string = { text ->
  "{text}.{encoding.toBase64Url(codeOf(text))}"
}

def isSigned: string, string -> bool = { text, code ->
  match encoding.fromBase64Url(code)
    | #some(bytes) -> crypto.constantTimeEquals(bytes, codeOf(text))
    | #invalidBase64 -> false
}

match sign("user=ada") \string.splitOnce(on = ".")
  | #some(text, code) -> println(isSigned(text, code), isSigned("user=grace", code))
  | #notFound -> println("not signed")

-- (true, false)
```

A real key is random, such as 32 of [`random.bytes`](./random#bytes), and kept out of the program's source.

# Reference

<!-- The reference below is generated from the doc comments in stdlib/ and packages/ by `nanyx stdlib-docs`: edit those, not this. -->

Cryptographic hashes, and what is built on them, each on bytes: [`sha256`](#sha256), a message's digest;
[`hmacSha256`](#hmacsha256), a code only those who share a key can write; and [`pbkdf2Sha256`](#pbkdf2sha256), a key made slowly
from a password. [`constantTimeEquals`](#constanttimeequals) compares secrets.

A digest is an `Array(UInt8)`, which `nanyx/encoding` writes as hexadecimal or base64, and a string is
hashed by its bytes, `string.toUtf8(text)`. For the random bytes of a key, a salt or a token, use
`random.bytes`, from `nanyx/random`, which says which hosts' are fit for it.

They are written in Nanyx, so they need nothing from the host and give the same answer everywhere.

Import it with `import nanyx/crypto as crypto` to call `crypto.sha256(bytes)` as the docs do.

## `sha256`

```nanyx fragment
def sha256: array(UInt8) -> array(UInt8)
```

The SHA-256 digest of `bytes` (FIPS 180-4), 32 bytes. Bytes that differ at all have digests that
look unrelated, and no one knows how to find two that share one. It is fast, so it is no way to
keep a password: see [`pbkdf2Sha256`](#pbkdf2sha256).

```nanyx test
import nanyx/encoding as encoding

def digest = crypto.sha256(string.toUtf8("abc"))

assert(encoding.toHex(digest) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
```

## `hmacSha256`

```nanyx fragment
def hmacSha256: array(UInt8), array(UInt8) -> array(UInt8)
```

The HMAC-SHA-256 of a message (RFC 2104), 32 bytes, from the key and then the message:
`hmacSha256(key, message)`. Only someone who knows the key can work it out, so a message sent with
its code, such as a cookie or a webhook's body, shows who wrote it and that no one changed it. Check
one that arrives with [`constantTimeEquals`](#constanttimeequals).

```nanyx test
import nanyx/encoding as encoding

def code = crypto.hmacSha256(string.toUtf8("Jefe"), string.toUtf8("what do ya want for nothing?"))

assert(encoding.toHex(code) == "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843")
```

## `pbkdf2Sha256`

```nanyx fragment
def pbkdf2Sha256: array(UInt8), array(UInt8), int, int -> array(UInt8)
```

The key of `length` bytes that PBKDF2 (RFC 8018) derives, with HMAC-SHA-256, from `password` and
`salt` in `iterations` rounds: `pbkdf2Sha256(password, salt, 100_000, 32)`. The rounds make each guess
at the password slow. To keep a password, keep a salt of 16 random bytes made for it, the number of
rounds, and the key, and compare the key of a password given later with [`constantTimeEquals`](#constanttimeequals).

The more rounds, the harder a stolen key is to guess from; OWASP advises 600,000. They take longer here
than in a library written in machine code, two or three microseconds each, so that many
take well over a second.

Fewer than one round, or a negative length, stops the program, as [`crash`](prelude#crash) does.

```nanyx test
import nanyx/encoding as encoding

def key = crypto.pbkdf2Sha256(string.toUtf8("password"), string.toUtf8("salt"), 2, 20)

assert(encoding.toHex(key) == "ae4d0c95af6b46d32d0adff928f06dd02a303f8e")
```

## `constantTimeEquals`

```nanyx fragment
def constantTimeEquals: array(UInt8), array(UInt8) -> bool
```

Whether `xs` and `ys` are the same bytes, looking at all of them wherever they first differ. `==`
stops at the first difference, so how long it takes can tell someone who sends guesses at a code or a
token how much of one was right. Bytes of different lengths are told apart at once.

```nanyx test
import nanyx/crypto as crypto

assert(crypto.constantTimeEquals(Array[1, 2, 3], Array[1, 2, 3]))
assert(not crypto.constantTimeEquals(Array[1, 2, 3], Array[1, 2, 4]))
```

<!-- End of the generated reference. -->
