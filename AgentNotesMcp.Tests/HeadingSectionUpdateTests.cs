using System.Diagnostics;
using System.Text.Json;
using AgentNotes.Core;

namespace AgentNotesMcp.Tests;

public sealed class HeadingSectionUpdateTests
{
    private const string FixtureBody =
        "---\n" +
        "type: Claim\n" +
        "title: Card\n" +
        "---\n" +
        "\n" +
        "Intro paragraph before sections.\n" +
        "\n" +
        "## Раздел А\n" +
        "\n" +
        "Прямое содержимое раздела А.\n" +
        "\n" +
        "### Подраздел А1\n" +
        "\n" +
        "Содержимое подраздела А1.\n" +
        "\n" +
        "## Раздел Б\n" +
        "\n" +
        "Содержимое раздела Б.\n";

    [Fact]
    public void KbUpdate_Heading_ReplaceDirectContent_KeepsSubsections()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());
        WriteFixture(root, FixtureBody);

        var response = handlers.Handle("kb_update", Args(new
        {
            path = "card.md",
            heading = "Раздел А",
            section_content = "Новое прямое содержимое.\n",
        }));

        AssertUpdateOk(response);
        var text = File.ReadAllText(Path.Combine(root.Path, "knowledge", "card.md"));
        Assert.Contains("## Раздел А\n", text);
        Assert.Contains("Новое прямое содержимое.", text);
        Assert.DoesNotContain("Прямое содержимое раздела А.", text);
        // Subsection is preserved together with its content
        Assert.Contains("### Подраздел А1\n", text);
        Assert.Contains("Содержимое подраздела А1.", text);
        Assert.Contains("## Раздел Б\n", text);
        Assert.Contains("Содержимое раздела Б.", text);
        Assert.Contains("Intro paragraph before sections.", text);
    }

    [Fact]
    public void KbUpdate_Heading_ReplaceBySlug_FetchedFromOutline()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());
        WriteFixture(root, FixtureBody);

        var outline = handlers.Handle("kb_get", Args(new { path = "card.md", mode = "outline" }));
        using (var doc = JsonDocument.Parse(outline))
        {
            var sectionIds = doc.RootElement.GetProperty("section_ids");
            Assert.True(sectionIds.GetArrayLength() >= 3);
            var slug = sectionIds[0].GetString()!;
            Assert.NotEqual("Раздел А", slug);

            var response = handlers.Handle("kb_update", Args(new
            {
                path = "card.md",
                heading = slug,
                section_content = "Замена по slug.\n",
            }));
            AssertUpdateOk(response);
        }

        var text = File.ReadAllText(Path.Combine(root.Path, "knowledge", "card.md"));
        Assert.Contains("Замена по slug.", text);
        Assert.DoesNotContain("Прямое содержимое раздела А.", text);
        Assert.Contains("### Подраздел А1\n", text);
    }

    [Fact]
    public void KbUpdate_Heading_DeleteBranch_RemovesSubsections()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());
        WriteFixture(root, FixtureBody);

        var response = handlers.Handle("kb_update", Args(new
        {
            path = "card.md",
            heading = "Раздел А",
            delete_section = true,
        }));

        AssertUpdateOk(response);
        var text = File.ReadAllText(Path.Combine(root.Path, "knowledge", "card.md"));
        Assert.DoesNotContain("## Раздел А", text);
        Assert.DoesNotContain("Прямое содержимое раздела А.", text);
        Assert.DoesNotContain("### Подраздел А1", text);
        Assert.DoesNotContain("Содержимое подраздела А1.", text);
        Assert.Contains("## Раздел Б\n", text);
        Assert.Contains("Содержимое раздела Б.", text);
        Assert.Contains("Intro paragraph before sections.", text);
    }

    [Fact]
    public void KbUpdate_InsertAfterHeading_LandsAfterWholeBranch()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());
        WriteFixture(root, FixtureBody);

        var response = handlers.Handle("kb_update", Args(new
        {
            path = "card.md",
            insert_after_heading = "Раздел А",
            section_content = "## Новая секция\n\nВставлено после ветки.\n",
        }));

        AssertUpdateOk(response);
        var text = File.ReadAllText(Path.Combine(root.Path, "knowledge", "card.md"));
        var subsectionIndex = text.IndexOf("Содержимое подраздела А1.", StringComparison.Ordinal);
        var insertedIndex = text.IndexOf("## Новая секция", StringComparison.Ordinal);
        var branchBIndex = text.IndexOf("## Раздел Б", StringComparison.Ordinal);
        Assert.True(subsectionIndex >= 0 && insertedIndex > subsectionIndex && branchBIndex > insertedIndex,
            $"Order wrong: subsection={subsectionIndex}, inserted={insertedIndex}, branchB={branchBIndex}\n{text}");
    }

    [Fact]
    public void KbUpdate_InsertAfterHeading_EmptyKey_AppendsAtEnd()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());
        WriteFixture(root, FixtureBody);

        var response = handlers.Handle("kb_update", Args(new
        {
            path = "card.md",
            insert_after_heading = "",
            section_content = "## Хвост\n\nХвостовое содержимое.\n",
        }));

        AssertUpdateOk(response);
        var text = File.ReadAllText(Path.Combine(root.Path, "knowledge", "card.md"));
        var branchBContent = text.IndexOf("Содержимое раздела Б.", StringComparison.Ordinal);
        var tailIndex = text.IndexOf("Хвостовое содержимое.", StringComparison.Ordinal);
        Assert.True(tailIndex > branchBContent, $"Tail must be last\n{text}");
        Assert.EndsWith("Хвостовое содержимое.\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void KbUpdate_Heading_AmbiguousTitle_ReportsCandidateSlugs()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());
        var body = FixtureBody +
            "\n### Общая заметка про свет\n\nПервая заметка.\n" +
            "\n### Общая заметка про свет\n\nВторая заметка.\n";
        WriteFixture(root, body);

        // Two identical titles: their slugs ("общая-заметка-про-свет", "...-1") never equal the
        // space-separated key, so the title match is genuinely ambiguous.
        var ex = Assert.Throws<ArgumentException>(() => handlers.Handle("kb_update", Args(new
        {
            path = "card.md",
            heading = "Общая заметка про свет",
            section_content = "Замена.\n",
        })));
        Assert.Contains("ambiguous", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unique slug", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KbUpdate_Heading_InsideCodeFence_IsNotAHeading()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());
        var body = FixtureBody +
            "\n```text\n" +
            "# Не заголовок\n" +
            "строка внутри код-фенса\n" +
            "```\n";
        WriteFixture(root, body);

        // "Не заголовок" lives inside a fenced code block — the AST must not see it as a heading.
        var notFound = Assert.Throws<ArgumentException>(() => handlers.Handle("kb_update", Args(new
        {
            path = "card.md",
            heading = "Не заголовок",
            section_content = "Никогда.\n",
        })));
        Assert.Contains("not found", notFound.Message, StringComparison.OrdinalIgnoreCase);

        // Updating a real heading (Раздел А) leaves the fenced bytes of Раздел Б untouched.
        var response = handlers.Handle("kb_update", Args(new
        {
            path = "card.md",
            heading = "Раздел А",
            section_content = "Замена А.\n",
        }));
        AssertUpdateOk(response);
        var text = File.ReadAllText(Path.Combine(root.Path, "knowledge", "card.md"));
        Assert.Contains("```text\n# Не заголовок\nстрока внутри код-фенса\n```", text, StringComparison.Ordinal);
        Assert.Contains("Замена А.", text);
        Assert.DoesNotContain("Прямое содержимое раздела А.", text);
    }

    [Fact]
    public void KbUpdate_Heading_ConflictsWithSectionId_Throws()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());
        WriteFixture(root, FixtureBody);

        var ex = Assert.Throws<ArgumentException>(() => handlers.Handle("kb_update", Args(new
        {
            path = "card.md",
            section_id = "some-block",
            heading = "Раздел А",
            section_content = "Замена.\n",
        })));
        Assert.Contains("not both", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KbUpdate_Heading_SectionContentWithFrontmatter_Throws()
    {
        using var root = CreateGitKbRoot();
        if (root is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var handlers = new ToolHandlers(new NotesStorage());
        WriteFixture(root, FixtureBody);

        var ex = Assert.Throws<ArgumentException>(() => handlers.Handle("kb_update", Args(new
        {
            path = "card.md",
            heading = "Раздел А",
            section_content = "---\ntype: Claim\n---\n\nЗапрещено.\n",
        })));
        Assert.Contains("must not contain YAML frontmatter", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------
    // Fixture helpers (same conventions as ConceptCrudTests)
    // ------------------------------------------------------------------

    private static void AssertUpdateOk(string response)
    {
        using var doc = JsonDocument.Parse(response);
        var json = doc.RootElement;
        Assert.True(json.GetProperty("ok").GetBoolean(), response);
        var validation = json.GetProperty("validation");
        Assert.True(validation.GetProperty("ok").GetBoolean(), response);
        Assert.True(validation.GetProperty("graph_valid").GetBoolean(), response);
        Assert.Equal(0, validation.GetProperty("okf_errors").GetInt32());
        Assert.Equal(0, validation.GetProperty("okf_warnings").GetInt32());
    }

    private static void WriteFixture(TempGitRoot root, string body)
    {
        var knowledgeDir = Path.Combine(root.Path, "knowledge");
        Directory.CreateDirectory(knowledgeDir);
        File.WriteAllText(Path.Combine(knowledgeDir, "card.md"), body);
        Assert.Equal(0, Git(root.Path, "add", "-A"));
        Assert.Equal(0, Git(root.Path, "commit", "-m", "fixture"));
    }

    private static IReadOnlyDictionary<string, JsonElement> Args(object obj)
    {
        var json = JsonSerializer.Serialize(obj);
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
    }

    private static TempGitRoot? CreateGitKbRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "AgentNotesMcpTests", "heading-sections", Guid.NewGuid().ToString("N"));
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
