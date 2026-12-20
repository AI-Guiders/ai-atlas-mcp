using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentNotes.Core;
using McpToolManifest;
using ModelContextProtocol.Protocol;

namespace AgentNotesMcp.Tests;

public sealed class McpToolManifestTests
{
    [Fact]
    public void Mcp_tools_manifest_matches_ToolCatalog_names_and_descriptions()
    {
        var manifestPath = Path.Combine(AppContext.BaseDirectory, "mcp-tools.manifest.json");
        Assert.True(File.Exists(manifestPath), $"Missing copied manifest: {manifestPath}");

        var doc = McpToolManifestReader.Load(manifestPath);
        var validation = McpToolManifestReader.Validate(doc);
        Assert.True(validation.Count == 0, string.Join(Environment.NewLine, validation));

        Assert.Equal("agent-notes-mcp", doc.McpId);

        var catalog = ToolCatalog.Build();
        var manifestNames = doc.Tools.Select(t => t.Name).ToArray();
        var catalogNames = catalog.Select(t => t.Name).ToArray();
        var nameDiff = ToolCatalogNameComparer.Compare(manifestNames, catalogNames);
        Assert.True(nameDiff.Count == 0, string.Join(Environment.NewLine, nameDiff));

        var catalogByName = catalog.ToDictionary(t => t.Name, t => t.Description, StringComparer.Ordinal);
        Assert.Equal(catalogByName.Count, doc.Tools.Count);
        foreach (var tool in doc.Tools)
        {
            Assert.True(catalogByName.TryGetValue(tool.Name, out var expected), $"Unexpected tool in manifest: {tool.Name}");
            Assert.Equal(expected, tool.Description);
        }
    }

    [Fact]
    public void ToolCatalog_ExposesOnlyFiveUniversalOkfTools_WithObjectOutputSchemas_AndConformingStructuredContent()
    {
        var catalog = ToolCatalog.Build();
        Assert.Equal(
            ["okf_list", "okf_get", "okf_add", "okf_update", "okf_delete"],
            catalog.Select(t => t.Name).ToArray());

        string[] forbiddenAtlasParams = ["world", "contour", "layer", "scope", "project", "epistemic", "allowed_roots", "knowledge_path"];
        foreach (var tool in catalog)
        {
            Assert.Equal("object", tool.InputSchema.GetProperty("type").GetString());
            var inputProps = tool.InputSchema.GetProperty("properties");
            foreach (var forbidden in forbiddenAtlasParams)
                Assert.False(inputProps.TryGetProperty(forbidden, out _), $"Tool '{tool.Name}' should not expose KB/Atlas-specific input property '{forbidden}'.");

            Assert.True(tool.OutputSchema.HasValue, $"Tool '{tool.Name}' must declare OutputSchema.");
            Assert.Equal("object", tool.OutputSchema.Value.GetProperty("type").GetString());
        }

        var schemas = catalog.ToDictionary(t => t.Name, t => t.OutputSchema!.Value, StringComparer.Ordinal);

        var tempDir = Path.Combine(Path.GetTempPath(), "okf-mcp-schema-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tempDir, "profile.json"),
                """
                {
                  "name": "test-okf-profile",
                  "version": "0.1.0",
                  "okf_version": "0.3",
                  "types": {
                    "Claim": { "fields": { "sort": { "type": "string" } } },
                    "Operator": { "fields": { "proves": { "type": "list" } } }
                  }
                }
                """,
                new UTF8Encoding(false));

            var handlers = new ToolHandlers(new NotesStorage());

            static CallToolResult Invoke(ToolHandlers h, string name, object payload, JsonElement schema)
            {
                var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload)))
                {
                    foreach (var p in doc.RootElement.EnumerateObject())
                        dict[p.Name] = p.Value.Clone();
                }

                var text = h.Handle(name, dict);
                var isError = h.IsWriteError(name, text);
                var res = ToolHandlers.CreateCallToolResult(text, isError);
                Assert.False(res.IsError);
                Assert.True(res.StructuredContent.HasValue, $"{name} must populate StructuredContent.");
                var textBlock = Assert.IsType<TextContentBlock>(Assert.Single(res.Content));
                using var parsedText = JsonDocument.Parse(textBlock.Text);
                Assert.Equal(JsonValueKind.Object, parsedText.RootElement.ValueKind);
                AssertJsonConformsToObjectSchema(res.StructuredContent.Value, schema, name);
                return res;
            }

            // 1. okf_add
            Invoke(handlers, "okf_add", new
            {
                bundle = tempDir,
                type = "Claim",
                title = "Axiom One",
                status = "stable",
                path = "claims/01-axiom.md",
                fields = new { sort = "M" },
                body = "# Axiom One\n\n## Statement\n\nExact discrete postulate.\n"
            }, schemas["okf_add"]);

            Invoke(handlers, "okf_add", new
            {
                bundle = tempDir,
                type = "Operator",
                title = "Operator Alpha",
                status = "stable",
                path = "operators/alpha.md",
                fields = new { proves = new[] { "claims/01-axiom.md" } },
                body = "# Operator Alpha\n\n## Action\n\nMaps state to state.\n"
            }, schemas["okf_add"]);

            // 2. okf_list (with and without validation)
            var listRes = Invoke(handlers, "okf_list", new
            {
                bundle = tempDir,
                include_fields = true,
                validate = true
            }, schemas["okf_list"]);
            Assert.Equal(2, listRes.StructuredContent!.Value.GetProperty("total").GetInt32());

            // 3. okf_get across all modes: outline, full, section, slice, path, mermaid, closure, dependents
            Invoke(handlers, "okf_get", new { bundle = tempDir, path = "operators/alpha.md", mode = "outline" }, schemas["okf_get"]);
            var fullRes = Invoke(handlers, "okf_get", new { bundle = tempDir, path = "claims/01-axiom.md", mode = "full" }, schemas["okf_get"]);
            Assert.Contains("Exact discrete postulate.", fullRes.StructuredContent!.Value.GetProperty("content").GetString());
            var secRes = Invoke(handlers, "okf_get", new { bundle = tempDir, path = "claims/01-axiom.md", section = "statement" }, schemas["okf_get"]);
            Assert.Equal("section", secRes.StructuredContent!.Value.GetProperty("mode").GetString());
            Invoke(handlers, "okf_get", new { bundle = tempDir, path = "operators/alpha.md", mode = "slice", hops = 1 }, schemas["okf_get"]);
            Invoke(handlers, "okf_get", new { bundle = tempDir, path = "operators/alpha.md", mode = "path", target = "claims/01-axiom.md" }, schemas["okf_get"]);
            Invoke(handlers, "okf_get", new { bundle = tempDir, path = "operators/alpha.md", mode = "mermaid", hops = 1 }, schemas["okf_get"]);
            Invoke(handlers, "okf_get", new { bundle = tempDir, path = "operators/alpha.md", mode = "closure" }, schemas["okf_get"]);
            Invoke(handlers, "okf_get", new { bundle = tempDir, path = "claims/01-axiom.md", mode = "dependents" }, schemas["okf_get"]);

            // 4. okf_update (using boolean where selector)
            Invoke(handlers, "okf_update", new
            {
                bundle = tempDir,
                where = new { type = new { eq = "Claim" }, sort = "M" },
                set = new { status = "stable" },
                append_body = "\nVerified.\n"
            }, schemas["okf_update"]);

            // 5. okf_delete
            Invoke(handlers, "okf_delete", new { bundle = tempDir, path = "operators/alpha.md" }, schemas["okf_delete"]);
            Invoke(handlers, "okf_delete", new { bundle = tempDir, path = "claims/01-axiom.md" }, schemas["okf_delete"]);

            // 6. Error result MUST omit StructuredContent per MCP spec
            var errRes = ToolHandlers.CreateCallToolResult("Error: missing concept", isError: true);
            Assert.True(errRes.IsError);
            Assert.False(errRes.StructuredContent.HasValue);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void AssertJsonConformsToObjectSchema(JsonElement instance, JsonElement schema, string path)
    {
        if (schema.TryGetProperty("type", out var typeProp))
        {
            var expectedType = typeProp.GetString();
            switch (expectedType)
            {
                case "object":
                    Assert.True(instance.ValueKind == JsonValueKind.Object, $"{path}: expected object, got {instance.ValueKind}");
                    if (schema.TryGetProperty("required", out var reqArr) && reqArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var req in reqArr.EnumerateArray())
                        {
                            var reqName = req.GetString()!;
                            Assert.True(instance.TryGetProperty(reqName, out _), $"{path}: missing required property '{reqName}'.");
                        }
                    }

                    var hasAdditional = !schema.TryGetProperty("additionalProperties", out var addProp)
                        || addProp.ValueKind != JsonValueKind.False;
                    var schemaProps = schema.TryGetProperty("properties", out var sp) && sp.ValueKind == JsonValueKind.Object
                        ? sp
                        : default;

                    foreach (var prop in instance.EnumerateObject())
                    {
                        if (schemaProps.ValueKind == JsonValueKind.Object && schemaProps.TryGetProperty(prop.Name, out var childSchema))
                        {
                            AssertJsonConformsToObjectSchema(prop.Value, childSchema, $"{path}.{prop.Name}");
                        }
                        else
                        {
                            Assert.True(hasAdditional, $"{path}: unexpected additional property '{prop.Name}'.");
                        }
                    }
                    break;

                case "array":
                    Assert.True(instance.ValueKind == JsonValueKind.Array, $"{path}: expected array, got {instance.ValueKind}");
                    if (schema.TryGetProperty("items", out var itemSchema))
                    {
                        var idx = 0;
                        foreach (var item in instance.EnumerateArray())
                        {
                            AssertJsonConformsToObjectSchema(item, itemSchema, $"{path}[{idx}]");
                            idx++;
                        }
                    }
                    break;

                case "string":
                    Assert.True(instance.ValueKind == JsonValueKind.String, $"{path}: expected string, got {instance.ValueKind}");
                    break;

                case "integer":
                    Assert.True(instance.ValueKind == JsonValueKind.Number && instance.TryGetInt64(out _), $"{path}: expected integer, got {instance.ValueKind}");
                    break;

                case "number":
                    Assert.True(instance.ValueKind == JsonValueKind.Number, $"{path}: expected number, got {instance.ValueKind}");
                    break;

                case "boolean":
                    Assert.True(instance.ValueKind is JsonValueKind.True or JsonValueKind.False, $"{path}: expected boolean, got {instance.ValueKind}");
                    break;
            }
        }
    }
}
