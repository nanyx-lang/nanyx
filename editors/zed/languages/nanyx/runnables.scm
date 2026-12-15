; An @entry def runs its file, and a @test def runs that test, from the Run button in the gutter.

((_
  (attribute
    name: (identifier) @_attribute)
  .
  (function_definition
    name: (_) @run))
  (#eq? @_attribute "entry")
  (#set! tag nanyx-entry))

((_
  (attribute
    name: (identifier) @_attribute)
  .
  (function_definition
    name: (_) @run @name))
  (#eq? @_attribute "test")
  (#set! tag nanyx-test))

((attribute
  name: (identifier) @_attribute
  (function_definition
    name: (_) @run))
  (#eq? @_attribute "entry")
  (#set! tag nanyx-entry))

((attribute
  name: (identifier) @_attribute
  (function_definition
    name: (_) @run @name))
  (#eq? @_attribute "test")
  (#set! tag nanyx-test))
