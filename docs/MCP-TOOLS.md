# Agent Notes MCP — каталог тулов

<!-- GENERATED:ToolCatalog START -->

> Автогенерация из `ToolCatalog.Build()` в репозитории. Не править этот блок вручную.
>
> Обновление: из каталога `agent-notes-mcp` выполнить `dotnet run --project tools/ExportMcpManifest -- --write`.
>
> Тексты совпадают с полем `description` у инструментов MCP; полная схема аргументов — в `inputSchema` (например через `list_tools`).

### `memory_health`

Быстрый health-check памяти: размер hot-context, обязательные секции, предупреждения по бюджету и рекомендации по compaction. Резолв scope: active_scope (если передан) → workspace-scope-map-v1 (по workspace_path) → опционально current: в секции active-scope (легаси) → иначе встроенный fallback (door-to-singularity).

### `route_context`

Подобрать релевантные секции из agent-notes.md по запросу и собрать компактный context-пакет (router-first). Не индексирует файлы knowledge/ — концепты KB подгружать отдельно через kb_get или recall_knowledge. Резолв scope: active_scope (если передан) → workspace-scope-map-v1 (по workspace_path) → опционально current: в секции active-scope (легаси) → иначе встроенный fallback (door-to-singularity).

### `write_agent_notes`

Записать заметки агента (полная замена файла). Путь hot-файла: primary knowledge root из --config → {корень}/agent-notes.md; иначе workspace_path/.cascade-ide/agent-notes.md. ВНИМАНИЕ: перезаписывает файл целиком; для добавления блока без риска стереть остальное используйте append_agent_notes.

### `append_agent_notes`

Добавить блок в конец заметок агента без перезаписи файла. Путь hot-файла: primary knowledge root из --config → {корень}/agent-notes.md; иначе workspace_path/.cascade-ide/agent-notes.md.

### `read_agent_notes`

По умолчанию — тот же hot slice, что read_hot_context (L0 + scope), не весь agent-notes.md. full=true — весь файл (только diff/миграция). section_id — одна секция. Путь hot-файла: primary knowledge root из --config.

### `read_hot_context`

Прочитать только горячий контекст (L0/L1) без загрузки архивного хвоста. Резолв scope: active_scope (если передан) → workspace-scope-map-v1 (по workspace_path) → опционально current: в секции active-scope (легаси) → иначе встроенный fallback (door-to-singularity).

### `upsert_agent_notes_section`

Точечно вставить/обновить секцию заметок по section_id без полной перезаписи файла. Секция оформляется маркерами <!-- section:ID --> ... <!-- /section:ID -->. При дублях/unclosed/orphan close — REJECTED (без silent append). Путь hot-файла — как у read_agent_notes.

### `delete_agent_notes_section`

Удалить секцию заметок по section_id (блок между <!-- section:ID --> и <!-- /section:ID -->). Если секции нет — NO_CHANGES. Путь hot-файла — как у read_agent_notes; перед удалением сохраняется ревизия.

### `list_agent_notes_revisions`

LEGACY (ADR-027): список ревизий из .revisions/. Новые записи больше не создают ревизий — история в git (git log --follow). Существующие .revisions остаются читаемыми.

### `rollback_agent_notes`

LEGACY (ADR-027): откатить заметки к ревизии из .revisions/. Новые ревизии не создаются — для свежей истории используй git (git log --follow agent-notes.md + git checkout <commit> -- agent-notes.md).

### `search_agent_notes`

HOT ONLY — grep agent-notes.md (L0/L1 session notes). Not corpus KB — use recall_knowledge for topics/playbooks/incidents. workspace_path optional when primary root from --config.

### `extract_from_archive`

Точечное извлечение фактов из архивной ревизии без чтения всего файла.

### `compact_hot_context`

Ужать hot-context: удалить дубли секций, нормализовать формат. По умолчанию preview, apply=true для записи.

### `validate_sections`

Проверить <!-- section:id --> разметку: ids, дубли, unclosed/orphan. Hot: workspace_path. Knowledge: file_path (+ knowledge_path|knowledge_root_id).

### `normalize_sections`

Починить разметку секций: дубли → keep last, убрать orphan/unclosed маркеры, канон блоков. По умолчанию preview; apply=true пишет. Hot: workspace_path. Knowledge: file_path.

### `kb_add`

Создать новую сущность (концепт OKF) в графе KB: type, title, произвольные поля fields (в YAML frontmatter) и опциональное body. Путь задаётся через path, dir (+ slug) или берётся из Template с path_pattern. Сериализация через OKF AST + автокоммит в git (ADR-027).

### `kb_get`

Прочитать сущность графа KB по path, id или фильтру where (напр. { project: "cascade-ide" }). mode=outline (default): полный frontmatter (включая все fields) + секции + входящие/исходящие связи графа; mode=full: текст; mode=slice|path|mermaid: графовый запрос; section: конкретная секция.

### `kb_update`

Точечно обновить сущность KB по path/id/where: изменить поля frontmatter (set, add, remove), обновить/удалить секцию тела (section_id/section_content/delete_section), append_body или перенести (move_to) через OKF AST round-trip + git commit (ADR-027).

### `kb_delete`

Удалить сущность KB по path/id/where. По умолчанию (force=false) запрещает удаление, если на узел ссылаются другие узлы графа. История сохраняется в git (ADR-027).

### `kb_list`

Проекция графа OKF по узлам и связям в knowledge/. Поддерживает булев фильтр where (and/or/not, операторы eq/neq/in/not_in/contains/exists по любым YAML-полям, tag и связям connected_to/edge_kind, а также плоский { state: "active", parent: "..." }), стандартные фильтры (type, domain, world, contour, layer, scope, project, status, trust, epistemic, edge_kind, connected_to, subdir, query) и validate=true.

### `recall_knowledge`

Unified KB recall — auto picks corpus (tags/search) then hot notes. Prefer this over search_agent_notes.

### `get_definition`

LLM-native pack: прочитать definition/misconception card (definitions/<id>.md). Возвращает fields + llm_cue + markdown. pack_id (напр. agent-operations-cdp) или pack_path; без pack — поиск по packs под allowed roots.

### `list_pack`

LLM-native pack: meta + definition_ids + process_ids + procedure_ids. Без pack_id — список packs в scope. CDP dogfood: pack_id=epistemic-scene.

### `get_process`

LLM-native pack: Guided Graph process из processes.toml (steps/gate/definition_anchors). Default pack=epistemic-scene, process=bug-radius-shrink. Agent Env: policy suggested_next=ask (без CIDE enqueue).

### `get_procedure`

LLM-native pack: when-card procedure из procedures.toml (host-rule analogue; ADR-0003). Default pack=epistemic-scene, procedure=kolb-journal-park. Тоньше process: trigger + 3–7 steps.

### `radius_gate_check`

Agent-side effectiveness gate: шаг OK iff delta_radius < 0; Bug DoD iff open_hypothesis_count==0. policy continue|ask. Перед promote claim.

<!-- GENERATED:ToolCatalog END -->

