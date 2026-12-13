using System.Diagnostics;
using System.Text.Json;
using AgentNotes.Core;

namespace AgentNotesMcp.Tests;

public sealed class ConceptCrudTests
{
    [Fact]
    public void KbAdd_Get_Update_List_Delete_Roundtrip_ViaGraphAndExtensions()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        var handlers = new ToolHandlers(storage);

        // 1. Add parent concept in a brand-new nested directory (tests GitHelper.IsFileDirty fix too)
        var addParentJson = handlers.Handle("kb_add", Args(new
        {
            type = "Project",
            title = "Parent Track",
            description = "Root track for testing",
            status = "stable",
            path = "work/projects/test-scope/parent-track/README.md",
            tags = new[] { "test", "parent" },
            fields = new Dictionary<string, object?>
            {
                ["project"] = "parent-track",
                ["state"] = "active",
                ["scope"] = "test-scope",
                ["goals"] = new[] { "Ship clean entity tools" },
                ["non_goals"] = new[] { "Hardcode schema in C#" }
            },
            body = "## Notes\n\nBody text preserved.\n"
        }));

        using (var doc = JsonDocument.Parse(addParentJson))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("work/projects/test-scope/parent-track/README.md", doc.RootElement.GetProperty("path").GetString());
        }

        // 2. Add child concept referencing parent and link
        var addChildJson = handlers.Handle("kb_add", Args(new
        {
            type = "Project",
            title = "Child Track",
            status = "stable",
            dir = "work/projects/test-scope/parent-track/child-track",
            slug = "README",
            fields = new Dictionary<string, object?>
            {
                ["project"] = "child-track",
                ["parent"] = "parent-track",
                ["state"] = "active",
                ["scope"] = "test-scope",
                ["goals"] = new[] { "Test parent graph edge" },
                ["non_goals"] = new[] { "Break roundtrip" },
                ["links"] = new Dictionary<string, object?>
                {
                    ["parent_hub"] = "work/projects/test-scope/parent-track/README.md"
                }
            }
        }));
        Assert.True(JsonDocument.Parse(addChildJson).RootElement.GetProperty("ok").GetBoolean());

        // 3. kb_get outline by `where` exposes all Extensions AND outgoing edges
        var getChildOutline = handlers.Handle("kb_get", Args(new
        {
            where = new Dictionary<string, string> { ["project"] = "child-track" },
            mode = "outline"
        }));
        using (var doc = JsonDocument.Parse(getChildOutline))
        {
            var fm = doc.RootElement.GetProperty("frontmatter");
            Assert.Equal("active", fm.GetProperty("state").GetString());
            Assert.Equal("parent-track", fm.GetProperty("parent").GetString());
            Assert.Equal("Test parent graph edge", fm.GetProperty("goals")[0].GetString());

            var outgoing = doc.RootElement.GetProperty("graph").GetProperty("outgoing");
            Assert.True(outgoing.GetArrayLength() >= 2);
        }

        // 4. kb_list filters by arbitrary `where` field (state=active, parent=parent-track)
        var listJson = handlers.Handle("kb_list", Args(new
        {
            type = "Project",
            where = new Dictionary<string, string> { ["state"] = "active", ["parent"] = "parent-track" },
            include_fields = true
        }));
        using (var doc = JsonDocument.Parse(listJson))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("total").GetInt32());
            var item = doc.RootElement.GetProperty("files")[0];
            Assert.Equal("work/projects/test-scope/parent-track/child-track/README.md", item.GetProperty("path").GetString());
            Assert.Equal("active", item.GetProperty("fields").GetProperty("state").GetString());
        }

        // 5. kb_update patches fields while preserving Markdown body verbatim
        var updateJson = handlers.Handle("kb_update", Args(new
        {
            where = new Dictionary<string, string> { ["project"] = "parent-track" },
            set = new Dictionary<string, object?> { ["state"] = "parked" },
            add = new Dictionary<string, object?> { ["goals"] = new[] { "Second goal" } }
        }));
        Assert.True(JsonDocument.Parse(updateJson).RootElement.GetProperty("ok").GetBoolean());

        var fullParent = handlers.Handle("kb_get", Args(new
        {
            path = "work/projects/test-scope/parent-track/README.md",
            mode = "full"
        }));
        Assert.Contains("state: parked", fullParent, StringComparison.Ordinal);
        Assert.Contains("Second goal", fullParent, StringComparison.Ordinal);
        Assert.Contains("Body text preserved.", fullParent, StringComparison.Ordinal);

        // 6. kb_delete refuses deleting parent while child references it, unless force=true
        var ex = Assert.Throws<InvalidOperationException>(() =>
            handlers.Handle("kb_delete", Args(new { where = new Dictionary<string, string> { ["project"] = "parent-track" } })));
        Assert.Contains("reference it", ex.Message, StringComparison.OrdinalIgnoreCase);

        var delChild = handlers.Handle("kb_delete", Args(new { where = new Dictionary<string, string> { ["project"] = "child-track" } }));
        Assert.True(JsonDocument.Parse(delChild).RootElement.GetProperty("ok").GetBoolean());
        var delParent = handlers.Handle("kb_delete", Args(new { where = new Dictionary<string, string> { ["project"] = "parent-track" } }));
        Assert.True(JsonDocument.Parse(delParent).RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void KbAdd_UsesTemplatePathPattern_WhenTemplateDeclaresTargetType()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());

        handlers.Handle("kb_add", Args(new
        {
            type = "Template",
            title = "Template Widget",
            status = "stable",
            path = "templates/widget.md",
            fields = new Dictionary<string, object?>
            {
                ["target_type"] = "Widget",
                ["path_pattern"] = "widgets/{area}/{slug}.md"
            }
        }));

        var added = handlers.Handle("kb_add", Args(new
        {
            type = "Widget",
            title = "My First Widget",
            fields = new Dictionary<string, object?> { ["area"] = "ui" }
        }));

        using var doc = JsonDocument.Parse(added);
        Assert.Equal("widgets/ui/my-first-widget.md", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void KbAdd_And_KbGet_ResolveParentDirAndRejectAmbiguousAndTraversal()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());

        handlers.Handle("kb_add", Args(new
        {
            type = "Template",
            title = "Task Under Parent",
            status = "stable",
            path = "templates/task.md",
            fields = new Dictionary<string, object?>
            {
                ["target_type"] = "Task",
                ["path_pattern"] = "{parent_dir}/tasks/{slug}.md"
            }
        }));

        handlers.Handle("kb_add", Args(new
        {
            type = "Project",
            title = "Alpha Hub",
            path = "work/projects/alpha/notes/README.md",
            fields = new Dictionary<string, object?>
            {
                ["project"] = "alpha-hub",
                ["aliases"] = new[] { "alpha-alias" }
            }
        }));

        handlers.Handle("kb_add", Args(new
        {
            type = "Project",
            title = "Beta Hub",
            path = "work/projects/beta/notes/README.md",
            fields = new Dictionary<string, object?> { ["project"] = "beta-hub" }
        }));

        // {parent_dir} resolves parent via alias
        var addedTask = handlers.Handle("kb_add", Args(new
        {
            type = "Task",
            title = "Verify Tree",
            fields = new Dictionary<string, object?> { ["parent"] = "alpha-alias" }
        }));
        using (var doc = JsonDocument.Parse(addedTask))
        {
            Assert.Equal("work/projects/alpha/notes/tasks/verify-tree.md", doc.RootElement.GetProperty("path").GetString());
        }

        // kb_get resolves by partial tree suffix
        var getBySuffix = handlers.Handle("kb_get", Args(new { id = "beta/notes", mode = "outline" }));
        using (var doc = JsonDocument.Parse(getBySuffix))
        {
            Assert.Equal("work/projects/beta/notes/README.md", doc.RootElement.GetProperty("file_path").GetString());
        }

        // kb_get rejects colliding bare directory/README names instead of picking silently
        var ambiguousEx = Assert.Throws<ArgumentException>(() =>
            handlers.Handle("kb_get", Args(new { id = "notes" })));
        Assert.Contains("Ambiguous", ambiguousEx.Message, StringComparison.OrdinalIgnoreCase);

        // kb_get rejects path traversal
        Assert.Throws<ArgumentException>(() =>
            handlers.Handle("kb_get", Args(new { path = "../../outside.md" })));

        // kb_add refuses ambiguous parent in {parent_dir}
        var ambiguousParentEx = Assert.Throws<ArgumentException>(() =>
            handlers.Handle("kb_add", Args(new
            {
                type = "Task",
                title = "Ambiguous Task",
                fields = new Dictionary<string, object?> { ["parent"] = "notes" }
            })));
        Assert.Contains("Ambiguous", ambiguousParentEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyDictionary<string, JsonElement> Args(object obj)
    {
        var json = JsonSerializer.Serialize(obj);
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
    }

    private static TempGitRoot? CreateGitKbRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "AgentNotesMcpTests", "conceptcrud", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(path, "knowledge", "work", "local"));
        File.WriteAllText(Path.Combine(path, "knowledge", "index.md"), "---\nokf_version: \"0.3\"\ntitle: Test\n---\n");

        if (Git(path, "init") != 0) { TryCleanup(path); return null; }
        if (Git(path, "config", "user.name", "mcp-test") != 0) { TryCleanup(path); return null; }
        if (Git(path, "config", "user.email", "mcp-test@example.invalid") != 0) { TryCleanup(path); return null; }
        Git(path, "add", "--", "knowledge/index.md");
        Git(path, "commit", "-m", "init");

        return new TempGitRoot(path);
    }

    private static int Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        process.WaitForExit(15_000);
        return process.ExitCode;
    }

    private static void TryCleanup(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { }
    }

    private sealed class TempGitRoot(string path) : IDisposable
    {
        public string Path { get; } = path;
        public void Dispose() => TryCleanup(Path);
    }
}
