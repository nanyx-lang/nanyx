(function_definition) @function.around

(function_definition
  value: (lambda) @function.inside)

(lambda) @function.around

(type_definition) @class.around

(context_definition) @class.around

[
  (comment)
  (doc_comment)
  (block_comment)
] @comment.around
