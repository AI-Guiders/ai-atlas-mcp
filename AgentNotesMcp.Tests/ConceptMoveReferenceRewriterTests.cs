using System.Diagnostics;
using System.Text.Json;
using AgentNotes.Core;

namespace AgentNotesMcp.Tests;

public sealed class ConceptMoveReferenceRewriterTests
{
    // ------------------------------------------------------------------
    // Unit tests: pure text rewriter (RewriteReferencesInText / RewriteMovedBodyLinks)
    // ------------------------------------------------------------------

    [Fact]
    public void RewriteReferencesInText_UpdatesFrontmatterAndBodyLinks_WithBoundaries()
    {
        const string text =
            "---\n" +
            "type: Claim\n" +
            "depends_on:\n" +
            "  - guide/a.md\n" +
            "  - guide/a\n" +
            "file: lean/guide/a.md\n" +
            "backup: guide/a.md.bak\n" +
            "---\n" +
            "\n" +
            "See [a](a.md) and [a2](a.md#sec \"Title\") and [b](b.md).\n" +
            "Prose guide/a.md mention stays.\n" +
            "```text\n" +
            "// ](a.md) inside fence stays\n" +
            "```\n";

        var (newText, fmCount, linkCount) = NotesStorage.RewriteReferencesInText(text, "guide", "guide/a.md", "deep/nested/a.md");

        Assert.Equal(2, fmCount);
        Assert.Equal(2, linkCount);
        Assert.Contains("- deep/nested/a.md\n", newText);
        Assert.Contains("- deep/nested/a\n", newText);
        Assert.Contains("file: lean/guide/a.md", newText);
        Assert.Contains("backup: guide/a.md.bak", newText);
        Assert.Contains("[a](../deep/nested/a.md)", newText);
        Assert.Contains("[a2](../deep/nested/a.md#sec \"Title\")", newText);
        Assert.Contains("[b](b.md)", newText);
        Assert.Contains("Prose guide/a.md mention stays.", newText);
        Assert.Contains("// ](a.md) inside fence stays", newText);
    }

    [Fact]
    public void RewriteReferencesInText_WithoutFrontmatter_RewritesInlineAndReferenceDefinitions()
    {
        const string text = "Link [x](sub/a.md) here.\nShortcut [y][a] stays via its definition.\n\n[a]: sub/a.md \"t\"\n";

        var (newText, fmCount, linkCount) = NotesStorage.RewriteReferencesInText(text, "", "sub/a.md", "other/b.md");

        Assert.Equal(0, fmCount);
        Assert.Equal(2, linkCount);
        Assert.Contains("[x](other/b.md)", newText);
        Assert.Contains("[a]: other/b.md \"t\"", newText);
    }

    [Fact]
    public void RewriteMovedBodyLinks_RepointsOwnLinksToNewDirectory()
    {
        const string text = "---\ntype: Claim\ntitle: A\n---\n\nSibling [b](b.md) and up [t](../top.md) and [self](a.md).\n";

        var moved = NotesStorage.RewriteMovedBodyLinks(text, "guide/a.md", "deep/nested/a.md");

        Assert.StartsWith("---\ntype: Claim", moved);
        Assert.Contains("[b](../../guide/b.md)", moved);
        Assert.Contains("[t](../../top.md)", moved);
        Assert.Contains("[self](a.md)", moved);
    }

    [Fact]
    public void ResolveHref_RejectsUrlsAnchorsAndRootEscapes()
    {
        Assert.Null(NotesStorage.ResolveHref("guide", "https://example.com/guide/a.md").Canon);
        Assert.Null(NotesStorage.ResolveHref("guide", "#section").Canon);
        Assert.Null(NotesStorage.ResolveHref("guide", "../../../outside.md").Canon);
        Assert.Equal("guide/a.md", NotesStorage.ResolveHref("guide", "a.md").Canon);
        Assert.Equal("a.md", NotesStorage.ResolveHref("guide", "../a.md").Canon);
        Assert.Equal("top.md", NotesStorage.ResolveHref("deep/nested", "../../top.md").Canon);
    }

    // ------------------------------------------------------------------
    // Integration tests: kb_update with move_to rewrites the whole bundle
    // ------------------------------------------------------------------

    [Fact]
    public void KbUpdate_MoveTo_RewritesReferences_AcrossBundle_AndKeepsValidationClean()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());

        var knowledgeDir = Path.Combine(root.Path, "knowledge");
        Directory.CreateDirectory(Path.Combine(knowledgeDir, "guide"));

        File.WriteAllText(Path.Combine(knowledgeDir, "top.md"),
            "---\ntype: Claim\ntitle: Top\ndepends_on:\n  - guide/a.md\n---\n\nLink [a](guide/a.md) and [b](guide/b.md).\n");
        File.WriteAllText(Path.Combine(knowledgeDir, "guide", "a.md"),
            "---\ntype: Claim\ntitle: A\n---\n\nCard A. Sibling [b](b.md) and up [t](../top.md).\n");
        File.WriteAllText(Path.Combine(knowledgeDir, "guide", "b.md"),
            "---\ntype: Claim\ntitle: B\ndepends_on:\n  - guide/a.md\n  - guide/a\n---\n\nLink [a](a.md) and [a2](a.md#sec).\nProse about guide/a.md stays.\n\n```text\n](a.md) inside fence stays\n```\n");
        Assert.Equal(0, Git(root.Path, "add", "-A"));
        Assert.Equal(0, Git(root.Path, "commit", "-m", "fixture"));

        var response = handlers.Handle("kb_update", Args(new { path = "guide/a.md", move_to = "deep/nested/a.md" }));

        using (var doc = JsonDocument.Parse(response))
        {
            var json = doc.RootElement;
            Assert.True(json.GetProperty("ok").GetBoolean());
            Assert.Equal("move+update", json.GetProperty("operation").GetString());
            Assert.Equal("deep/nested/a.md", json.GetProperty("path").GetString());
            Assert.Equal("guide/a.md", json.GetProperty("previous_path").GetString());

            var rewritten = json.GetProperty("rewritten_references");
            Assert.Equal(2, rewritten.GetArrayLength());
            var byPath = rewritten.EnumerateArray().ToDictionary(e => e.GetProperty("path").GetString()!);
            var topEntry = byPath["top.md"];
            Assert.Equal(1, topEntry.GetProperty("frontmatter").GetInt32());
            Assert.Equal(1, topEntry.GetProperty("links").GetInt32());
            var bEntry = byPath["guide/b.md"];
            Assert.Equal(2, bEntry.GetProperty("frontmatter").GetInt32());
            Assert.Equal(2, bEntry.GetProperty("links").GetInt32());

            var validation = json.GetProperty("validation");
            Assert.True(validation.GetProperty("ok").GetBoolean());
            Assert.True(validation.GetProperty("graph_valid").GetBoolean());
            Assert.Equal(0, validation.GetProperty("okf_errors").GetInt32());
            Assert.Equal(0, validation.GetProperty("okf_warnings").GetInt32());
        }

        var top = File.ReadAllText(Path.Combine(knowledgeDir, "top.md"));
        Assert.Contains("- deep/nested/a.md", top);
        Assert.Contains("[a](deep/nested/a.md)", top);
        Assert.Contains("[b](guide/b.md)", top);

        var b = File.ReadAllText(Path.Combine(knowledgeDir, "guide", "b.md"));
        Assert.Contains("- deep/nested/a.md", b);
        Assert.Contains("- deep/nested/a\n", b);
        Assert.Contains("[a](../deep/nested/a.md)", b);
        Assert.Contains("[a2](../deep/nested/a.md#sec)", b);
        Assert.Contains("Prose about guide/a.md stays.", b);
        Assert.Contains("](a.md) inside fence stays", b);

        var moved = File.ReadAllText(Path.Combine(knowledgeDir, "deep", "nested", "a.md"));
        Assert.Contains("Card A. Sibling [b](../../guide/b.md) and up [t](../../top.md).", moved);
        Assert.False(File.Exists(Path.Combine(knowledgeDir, "guide", "a.md")));

        var movedCard = handlers.Handle("kb_get", Args(new { path = "deep/nested/a.md", mode = "outline" }));
        Assert.True(JsonDocument.Parse(movedCard).RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void KbUpdate_MoveTo_SameDirectoryRename_UpdatesReferencesInPlace()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());

        var knowledgeDir = Path.Combine(root.Path, "knowledge");
        Directory.CreateDirectory(Path.Combine(knowledgeDir, "guide"));

        File.WriteAllText(Path.Combine(knowledgeDir, "top.md"),
            "---\ntype: Claim\ntitle: Top\ndepends_on:\n  - guide/a.md\n---\n\nLink [a](guide/a.md).\n");
        File.WriteAllText(Path.Combine(knowledgeDir, "guide", "a.md"),
            "---\ntype: Claim\ntitle: A\n---\n\nSibling [b](b.md) stays.\n");
        File.WriteAllText(Path.Combine(knowledgeDir, "guide", "b.md"),
            "---\ntype: Claim\ntitle: B\ndepends_on:\n  - guide/a\n---\n\nLink [a](a) stays a link.\n");
        Assert.Equal(0, Git(root.Path, "add", "-A"));
        Assert.Equal(0, Git(root.Path, "commit", "-m", "fixture"));

        var response = handlers.Handle("kb_update", Args(new { path = "guide/a.md", move_to = "guide/a2.md" }));

        using (var doc = JsonDocument.Parse(response))
        {
            var json = doc.RootElement;
            Assert.True(json.GetProperty("ok").GetBoolean());
            var rewritten = json.GetProperty("rewritten_references");
            Assert.Equal(2, rewritten.GetArrayLength());
            var validation = json.GetProperty("validation");
            Assert.True(validation.GetProperty("ok").GetBoolean());
            Assert.Equal(0, validation.GetProperty("okf_errors").GetInt32());
            Assert.Equal(0, validation.GetProperty("okf_warnings").GetInt32());
        }

        var top = File.ReadAllText(Path.Combine(knowledgeDir, "top.md"));
        Assert.Contains("- guide/a2.md", top);
        Assert.Contains("[a](guide/a2.md)", top);

        var b = File.ReadAllText(Path.Combine(knowledgeDir, "guide", "b.md"));
        Assert.Contains("- guide/a2\n", b);
        Assert.Contains("[a](a2)", b);

        var moved = File.ReadAllText(Path.Combine(knowledgeDir, "guide", "a2.md"));
        Assert.Contains("Sibling [b](b.md) stays.", moved);
    }

    [Fact]
    public void KbUpdate_MoveTo_DestinationExists_Throws()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());

        var knowledgeDir = Path.Combine(root.Path, "knowledge");
        Directory.CreateDirectory(Path.Combine(knowledgeDir, "deep"));
        File.WriteAllText(Path.Combine(knowledgeDir, "a.md"), "---\ntype: Claim\ntitle: A\n---\n\nA.\n");
        File.WriteAllText(Path.Combine(knowledgeDir, "deep", "a.md"), "---\ntype: Claim\ntitle: Other\n---\n\nOther.\n");
        Assert.Equal(0, Git(root.Path, "add", "-A"));
        Assert.Equal(0, Git(root.Path, "commit", "-m", "fixture"));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            handlers.Handle("kb_update", Args(new { path = "a.md", move_to = "deep/a.md" })));
        Assert.Contains("destination already exists", ex.Message);
    }

    [Fact]
    public void KbUpdate_MoveTo_LonelyCard_ReportsNoRewrites()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());

        var knowledgeDir = Path.Combine(root.Path, "knowledge");
        File.WriteAllText(Path.Combine(knowledgeDir, "solo.md"), "---\ntype: Claim\ntitle: Solo\n---\n\nNo references at all.\n");
        Assert.Equal(0, Git(root.Path, "add", "-A"));
        Assert.Equal(0, Git(root.Path, "commit", "-m", "fixture"));

        var response = handlers.Handle("kb_update", Args(new { path = "solo.md", move_to = "other/solo.md" }));

        using (var doc = JsonDocument.Parse(response))
        {
            var json = doc.RootElement;
            Assert.True(json.GetProperty("ok").GetBoolean());
            Assert.True(json.TryGetProperty("rewritten_references", out var rewritten));
            Assert.Equal(0, rewritten.GetArrayLength());
            var validation = json.GetProperty("validation");
            Assert.True(validation.GetProperty("ok").GetBoolean());
            Assert.Equal(0, validation.GetProperty("okf_warnings").GetInt32());
        }

        Assert.True(File.Exists(Path.Combine(knowledgeDir, "other", "solo.md")));
        Assert.False(File.Exists(Path.Combine(knowledgeDir, "solo.md")));
    }

    // ------------------------------------------------------------------
    // Fixture helpers (same conventions as ConceptCrudTests)
    // ------------------------------------------------------------------

    private static IReadOnlyDictionary<string, JsonElement> Args(object obj)
    {
        var json = JsonSerializer.Serialize(obj);
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
    }

    private static TempGitRoot? CreateGitKbRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "AgentNotesMcpTests", "move-refs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(path, "knowledge"));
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
