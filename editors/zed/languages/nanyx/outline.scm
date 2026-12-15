(module_declaration
  "module" @context
  name: (_) @name) @item

(function_definition
  "def" @context
  name: (_) @name) @item

(type_definition
  "type" @context
  name: (_) @name) @item

(context_definition
  "context" @context
  name: (_) @name) @item

(dimension_definition
  "dimension" @context
  name: (_) @name) @item

(unit_definition
  "unit" @context
  name: (_) @name) @item

(type_definition
  value: (record_type
    (record_field
      name: (_) @name) @item))

(context_definition
  value: (record_type
    (record_field
      name: (_) @name) @item))

(context_definition
  value: (modified_type
    (record_type
      (record_field
        name: (_) @name) @item)))
