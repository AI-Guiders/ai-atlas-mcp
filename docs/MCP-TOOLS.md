# Agent Notes MCP — каталог тулов

<!-- GENERATED:ToolCatalog START -->

> Автогенерация из `ToolCatalog.Build()` в репозитории. Не править этот блок вручную.
>
> Обновление: из каталога `agent-notes-mcp` выполнить `dotnet run --project tools/ExportMcpManifest -- --write`.
>
> Тексты совпадают с полем `description` у инструментов MCP; полная схема аргументов — в `inputSchema` (например через `list_tools`).

### `okf_list`

Query and validate concepts and relations in any OKF v0.3 bundle (directory with profile.json or OKF index.md). Supports boolean and relational filtering via where (and/or/not, eq/neq/in/not_in/contains/exists over any YAML frontmatter field, tag, and directed or undirected graph edges connected_to/outgoing_to/incoming_from/edge_kind/has_outgoing/has_incoming), substring query, custom fields projection, and bundle + profile.json graph validation.

### `okf_get`

Read a concept or traverse its graph neighborhood in an OKF v0.3 bundle by path, id, or unambiguous where filter. Modes: outline (default: full frontmatter fields + section outline + incoming/outgoing graph edges), full (Markdown content in JSON envelope), slice (k-hop subgraph), path (shortest path to target), mermaid (Mermaid neighborhood diagram), closure (topological prerequisite DAG closure), dependents (reverse topological dependent DAG closure).

### `okf_add`

Create a new OKF v0.3 concept in a bundle with type, title, arbitrary YAML frontmatter fields, and optional Markdown body. Path is resolved from explicit path, dir (+ slug), or a matching Template path_pattern, serialized via OKF AST and validated against bundle + profile.json rules.

### `okf_update`

Patch an existing OKF v0.3 concept selected by path, id, or where: mutate frontmatter fields (set, add, remove), replace/append Markdown body or update/delete a section block, or relocate via move_to with lossless OKF AST round-trip and post-write graph validation. Relocation also rewrites stale references across the bundle (body links pointing to the moved path and bundle-root-relative frontmatter refs in other concepts, plus the moved card's own body links) and reports them in rewritten_references. Sections can also be addressed by Markdown heading (heading param resolved via the Markdig AST: atomic replace of direct content, whole-branch delete, or insert_after_heading).

### `okf_delete`

Delete an OKF v0.3 concept selected by path, id, or where. By default (force=false), refuses deletion when incoming graph edges from other concepts reference the target node.

<!-- GENERATED:ToolCatalog END -->

