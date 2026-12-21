module Nanyx.Compiler.Tests.Features.Engine.Names

open Xunit
open Nanyx

// The one name of a definition (see Names, in The compiler's architecture): how it is written, and that what is
// written is read back as the name it was.

[<Fact>]
let ``A name is written as an import writes its module, then the definition as the module writes it`` () =
    Assert.Equal("warehouse/core.money:total", string (Name.ofDefinition "warehouse" "core.money" "total"))
    Assert.Equal("nanyx/deque:Deque.`==`", string (Name.ofDefinition "nanyx" "deque" "Deque.`==`"))
    Assert.Equal("script/lib.util:helper", Name.text (Name.ofDefinition "script" "lib.util" "helper"))

[<Fact>]
let ``An instance has the types it is used at after it, and a made-up function what it was made as`` () =
    let pushBack = Name.ofDefinition "nanyx" "deque" "Deque.pushBack"
    Assert.Equal("nanyx/deque:Deque.pushBack(int)", string (pushBack |> Name.at "int"))
    Assert.Equal("nanyx/deque:Deque.pushBack$lambda2", string (pushBack |> Name.made "lambda2"))
    let owned = pushBack |> Name.at "(int, string -> bool), #some(int) | #none" |> Name.made "lambda2" |> Name.made "owned"
    Assert.Equal("nanyx/deque:Deque.pushBack((int, string -> bool), #some(int) | #none)$lambda2$owned", string owned)
    Assert.Equal(pushBack, Name.definitionOf owned)

[<Theory>]
[<InlineData("warehouse/core.money:total")>]
[<InlineData("nanyx/deque:Deque.`==`")>]
[<InlineData("nanyx/deque:Deque.pushBack(int)")>]
[<InlineData("nanyx/deque:Deque.pushBack((int, string -> bool), #some(int) | #none)$lambda2$owned")>]
[<InlineData("warehouse/main:main$lambda1")>]
// An operator is in backticks, so one written with a bracket or a `$` is not taken for arguments or a made-up part.
[<InlineData("acme.web/http:`(`")>]
[<InlineData("acme.web/http:Money.`$`(int)$owned")>]
let ``A name written out is read back as the name it was`` (written: string) =
    let name = Name.ofText written
    Assert.Equal(written, Name.text name)
    Assert.Equal(Some name, Name.tryOfText written)

[<Fact>]
let ``The parts of a name read back are the parts it was made of`` () =
    let name = Name.ofText "acme.web/http.client:Money.`$`((int, int) -> bool)$lambda3$owned"
    Assert.Equal(
        { Package = "acme.web"; Module = "http.client"; Definition = "Money.`$`"; Arguments = "(int, int) -> bool"; Made = [ "lambda3"; "owned" ] },
        name)

[<Theory>]
[<InlineData("")>]
[<InlineData("total")>]
[<InlineData("core.money:total")>]
[<InlineData("warehouse/core.money")>]
[<InlineData("/core.money:total")>]
[<InlineData("warehouse/:total")>]
[<InlineData("warehouse/core.money:")>]
[<InlineData("warehouse/core.money:total(int")>]
[<InlineData("warehouse/core.money:total()")>]
[<InlineData("warehouse/core.money:total(int)owned")>]
[<InlineData("warehouse/core.money:total$")>]
[<InlineData("warehouse/core.money:total$lambda1$")>]
let ``A text that doesn't write a name is not read as one`` (written: string) =
    Assert.Equal(None, Name.tryOfText written)
    Assert.Throws<System.ArgumentException>(fun () -> Name.ofText written |> ignore) |> ignore