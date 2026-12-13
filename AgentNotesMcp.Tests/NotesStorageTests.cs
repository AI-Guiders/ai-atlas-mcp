using System.Text;
using System.Text.Json;
using AgentNotes.Core;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AgentNotesMcp.Tests;

public sealed class NotesStorageTests
{
    /// <summary>Seeds OKF Project Cards with <c>aliases:</c> and <c>scope:</c> in frontmatter (KB ADR 028 — replaces legacy <c>work/local/scope-alias-map.md</c>).</summary>
    internal static void SeedTestScopeAliasDefaultsForRoot(string canonTreeRoot) =>
        SeedTestScopeAliasDefaults(canonTreeRoot);

    private static void SeedTestScopeAliasDefaults(string canonTreeRoot)
    {
        SeedProjectCard(
            canonTreeRoot,
            scope: "door-to-singularity",
            project: "door-to-singularity",
            aliasesYaml: "[DTS, CP, current-projects]");
        SeedProjectCard(
            canonTreeRoot,
            scope: "portal",
            project: "edw-portal",
            aliasesYaml: "[EDWP, PTL]");
        SeedProjectCard(
            canonTreeRoot,
            scope: "harvester",
            project: "edw-harvester",
            aliasesYaml: "[EDWH, HRV]");
    }

    private static void SeedProjectCard(string canonTreeRoot, string scope, string project, string aliasesYaml)
    {
        var dir = Path.Combine(canonTreeRoot, "knowledge", "work", "projects", scope, project);
        Directory.CreateDirectory(dir);
        var readme = Path.Combine(dir, "README.md");
        if (!File.Exists(readme))
        {
            var content =
                $"""
                ---
                type: Project Card
                title: "{project}"
                project: {project}
                aliases: {aliasesYaml}
                scope: {scope}
                ---

                # {project}
                """;
            File.WriteAllText(readme, content + Environment.NewLine, Encoding.UTF8);
        }
    }
    [Fact]
    public void UpsertSection_CreatesAndUpdatesWithoutDuplicates()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "current-task", "first state"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "scope-door-to-singularity", "scope body"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "current-task", "second state"));

        var notes = storage.Read(temp.WorkspacePath);
        Assert.Contains("second state", notes);
        Assert.DoesNotContain("first state", notes);
        Assert.Equal(1, Count(notes, "<!-- section:current-task -->"));
        Assert.Equal(1, Count(notes, "<!-- /section:current-task -->"));
        Assert.Contains("scope body", notes);
    }

    [Fact]
    public void UpsertSection_RejectsDuplicateBlocks_DoesNotBloat()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        var broken =
            """
            <!-- section:current-task -->
            first
            <!-- /section:current-task -->

            <!-- section:current-task -->
            second
            <!-- /section:current-task -->
            """;
        Assert.Equal("OK", storage.Write(temp.WorkspacePath, broken));
        var before = storage.Read(temp.WorkspacePath);

        var ex = Assert.Throws<InvalidOperationException>(
            () => storage.UpsertSection(temp.WorkspacePath, "current-task", "third"));
        Assert.Contains("REJECTED", ex.Message, StringComparison.Ordinal);
        Assert.Contains("duplicate", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, storage.Read(temp.WorkspacePath));
    }

    [Fact]
    public void UpsertSection_RejectsUnclosedSection_DoesNotAppend()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        Assert.Equal("OK", storage.Write(temp.WorkspacePath,
            "<!-- section:current-task -->\norphan open\n"));
        var before = storage.Read(temp.WorkspacePath);

        var ex = Assert.Throws<InvalidOperationException>(
            () => storage.UpsertSection(temp.WorkspacePath, "current-task", "fixed"));
        Assert.Contains("REJECTED", ex.Message, StringComparison.Ordinal);
        Assert.Contains("unclosed", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, storage.Read(temp.WorkspacePath));
        Assert.Equal(1, Count(before, "<!-- section:current-task -->"));
    }

    [Fact]
    public void ValidateSections_ReportsDuplicates()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        Assert.Equal("OK", storage.Write(temp.WorkspacePath,
            """
            <!-- section:a -->
            one
            <!-- /section:a -->

            <!-- section:a -->
            two
            <!-- /section:a -->
            """));

        using var doc = JsonDocument.Parse(storage.ValidateSections(temp.WorkspacePath));
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("a", doc.RootElement.GetProperty("section_ids").EnumerateArray().Select(x => x.GetString()));
        Assert.True(doc.RootElement.GetProperty("duplicates").GetArrayLength() >= 1);
    }

    [Fact]
    public void NormalizeSections_CollapsesDuplicates_ApplyWrites()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        Assert.Equal("OK", storage.Write(temp.WorkspacePath,
            """
            preamble

            <!-- section:a -->
            one
            <!-- /section:a -->

            <!-- section:a -->
            two
            <!-- /section:a -->

            <!-- section:current-task -->
            open only
            """));

        var preview = storage.NormalizeSections(temp.WorkspacePath, apply: false);
        using (var doc = JsonDocument.Parse(preview))
        {
            Assert.True(doc.RootElement.GetProperty("changed").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("after").GetProperty("ok").GetBoolean());
        }

        Assert.Equal("OK", storage.NormalizeSections(temp.WorkspacePath, apply: true));
        var after = storage.Read(temp.WorkspacePath);
        Assert.Equal(1, Count(after, "<!-- section:a -->"));
        Assert.Contains("two", after);
        Assert.DoesNotContain("one", after);
        Assert.Contains("preamble", after);
        // Unclosed body may remain as plain text (do not delete agent content).
        Assert.DoesNotContain("<!-- section:current-task -->", after);
        using var afterDoc = JsonDocument.Parse(storage.ValidateSections(temp.WorkspacePath));
        Assert.True(afterDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "a", "three"));
    }

    [Fact]
    public void DeleteSection_RemovesBlock_ReturnsNoChangesWhenMissing()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        Assert.Equal("OK", storage.Write(temp.WorkspacePath,
            "head\n\n<!-- section:to-remove -->\nbody\n<!-- /section:to-remove -->\n\ntail"));
        Assert.Equal("OK", storage.DeleteSection(temp.WorkspacePath, "to-remove"));

        var after = storage.Read(temp.WorkspacePath);
        Assert.DoesNotContain("<!-- section:to-remove -->", after);
        Assert.DoesNotContain("body", after);
        Assert.Contains("head", after);
        Assert.Contains("tail", after);
        Assert.Equal("NO_CHANGES", storage.DeleteSection(temp.WorkspacePath, "to-remove"));
    }

    [Fact]
    public void Search_IsCaseInsensitive_AndRespectsHeadLimit()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        var content = string.Join('\n', new[]
        {
            "alpha one",
            "ALPHA two",
            "beta",
            "Alpha three"
        });
        Assert.Equal("OK", storage.Write(temp.WorkspacePath, content));

        var json = storage.Search(temp.WorkspacePath, "alpha", 2);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(3, root.GetProperty("total_matches").GetInt32());
        Assert.Equal(2, root.GetProperty("returned_matches").GetInt32());
        Assert.Equal(2, root.GetProperty("matches").GetArrayLength());
    }

    [Fact]
    public void Rollback_RestoresPreviousContent_FromLegacyRevisions()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        Assert.Equal("OK", storage.Write(temp.WorkspacePath, "v2"));

        // ADR-027: writes no longer create .revisions snapshots — seed a legacy revision explicitly.
        var revisionsDir = Path.Combine(Path.GetDirectoryName(temp.NotesFilePath)!, ".revisions");
        Directory.CreateDirectory(revisionsDir);
        File.WriteAllText(
            Path.Combine(revisionsDir, "20260101-000000-000-write-agent-notes-md-00000000.md"),
            "v1",
            Encoding.UTF8);

        var beforeRollback = ParseRevisionList(storage.ListRevisions(temp.WorkspacePath, 20));
        Assert.NotEmpty(beforeRollback);

        var rollbackResult = storage.Rollback(temp.WorkspacePath, null);
        Assert.StartsWith("OK (", rollbackResult, StringComparison.Ordinal);
        Assert.Equal("v1", storage.Read(temp.WorkspacePath));

        // Rollback itself must not create new revisions either.
        var afterRollback = ParseRevisionList(storage.ListRevisions(temp.WorkspacePath, 20));
        Assert.Single(afterRollback);
    }

    [Fact]
    public void Knowledge_WriteRead_WithExplicitKnowledgeRootPath()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        const string content = "# Test KB\n\nBody here.";

        Assert.Equal("OK", storage.WriteKnowledgeFile(root.Path, "kb-test-v1.md", content));
        Assert.Equal(content, storage.ReadKnowledgeFile(root.Path, "kb-test-v1.md"));
        Assert.True(File.Exists(Path.Combine(root.Path, "knowledge", "kb-test-v1.md")));
    }

    [Fact]
    public void Knowledge_Write_ShrinkWithoutAllow_Throws()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        Assert.Equal("OK", storage.WriteKnowledgeFile(root.Path, "shrink.md", "long-body-content-here"));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            storage.WriteKnowledgeFile(root.Path, "shrink.md", "short"));
        Assert.Contains("allow_shrink=true", ex.Message, StringComparison.Ordinal);
        Assert.Equal("long-body-content-here", storage.ReadKnowledgeFile(root.Path, "shrink.md"));
    }

    [Fact]
    public void Knowledge_Write_ShrinkWithAllow_Ok()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        Assert.Equal("OK", storage.WriteKnowledgeFile(root.Path, "shrink.md", "long-body-content-here"));
        Assert.Equal("OK", storage.WriteKnowledgeFile(root.Path, "shrink.md", "short", allowShrink: true));
        Assert.Equal("short", storage.ReadKnowledgeFile(root.Path, "shrink.md"));
    }

    [Fact]
    public void Write_EmitsNoBom_KnowledgeAndHotSection()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();

        Assert.Equal("OK", storage.WriteKnowledgeFile(root.Path, "bom-check.md", "# Заголовок\n\nтело\n"));
        AssertNoBom(Path.Combine(root.Path, "knowledge", "bom-check.md"));

        Assert.Equal("OK", storage.UpsertKnowledgeSection(root.Path, "bom-check-2.md", "bom-check-v1", "## Секция\n\nтело\n"));
        AssertNoBom(Path.Combine(root.Path, "knowledge", "bom-check-2.md"));

        storage.UpsertSection(root.Path, "bom-check-hot-v1", "## Hot\n\nтело\n");
        AssertNoBom(storage.GetNotesPath(root.Path));
    }

    /// <summary>BOM на первой строке делает её невидимой для анкорных правил — запись обязана быть без него.</summary>
    private static void AssertNoBom(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.False(
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            $"файл начинается с BOM (EF BB BF): {path}");
    }

    [Fact]
    public void Knowledge_Read_WhenFileMissing_ReturnsEmpty()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        Assert.Equal("", storage.ReadKnowledgeFile(root.Path, "missing.md"));
    }

    [Fact]
    public void Knowledge_Read_OffsetAndLimit_SlicesByOneBasedLines()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        storage.WriteKnowledgeFile(root.Path, "lines.md", "a\r\nb\nc\nd");
        var path = root.Path;
        Assert.Equal("b\nc", storage.ReadKnowledgeFile(path, "lines.md", 2, 2));
        Assert.Equal("c\nd", storage.ReadKnowledgeFile(path, "lines.md", 3, null));
        Assert.Equal("a\nb", storage.ReadKnowledgeFile(path, "lines.md", 1, 2));
        Assert.Equal("a\nb\nc\nd", storage.ReadKnowledgeFile(path, "lines.md", 1, null));
        Assert.Equal("d", storage.ReadKnowledgeFile(path, "lines.md", 4, 10));
        Assert.Equal("", storage.ReadKnowledgeFile(path, "lines.md", 5, 1));
        Assert.Equal("", storage.ReadKnowledgeFile(path, "lines.md", 1, 0));
    }

    [Fact]
    public void Knowledge_Outline_ReturnsSectionTocWithoutFullDump()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        storage.WriteKnowledgeFile(root.Path, "long.md",
            "# Title\n\n<!-- section:meta -->\n- id: demo\n<!-- /section:meta -->\n\n<!-- section:body -->\nline1\nline2\nline3\nline4\nline5\nline6\n<!-- /section:body -->\n");

        var json = storage.OutlineKnowledgeFile(root.Path, "long.md", previewLines: 2);
        Assert.Contains("\"mode\": \"outline\"", json);
        Assert.Contains("\"ok\": true", json);
        Assert.Contains("meta", json);
        Assert.Contains("body", json);
        Assert.DoesNotContain("line6", json);
        Assert.Contains("line1", json);
        Assert.Contains("\"id\": \"meta\"", json);
    }

    [Fact]
    public void Knowledge_Append_DoesNotOverwrite()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        storage.WriteKnowledgeFile(root.Path, "append-test.md", "first");
        Assert.Equal("OK", storage.AppendKnowledgeFile(root.Path, "append-test.md", "second"));
        Assert.Equal("first\nsecond", storage.ReadKnowledgeFile(root.Path, "append-test.md"));
    }

    [Fact]
    public void Knowledge_UpsertSection_InsertsThenUpdates()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        storage.WriteKnowledgeFile(root.Path, "sections.md", "preamble\n");

        Assert.Equal("OK", storage.UpsertKnowledgeSection(root.Path, "sections.md", "music-router", "load playbook-music-v1"));
        var afterInsert = storage.ReadKnowledgeFile(root.Path, "sections.md");
        Assert.Contains("<!-- section:music-router -->", afterInsert);
        Assert.Contains("load playbook-music-v1", afterInsert);

        Assert.Equal("OK", storage.UpsertKnowledgeSection(root.Path, "sections.md", "music-router", "load playbook-music-v1 and kb-*"));
        var afterUpdate = storage.ReadKnowledgeFile(root.Path, "sections.md");
        Assert.DoesNotContain("load playbook-music-v1\n", afterUpdate);
        Assert.Contains("load playbook-music-v1 and kb-*", afterUpdate);
        Assert.Equal(1, Count(afterUpdate, "<!-- section:music-router -->"));
    }

    [Fact]
    public void Knowledge_UpsertSection_RejectsDuplicate_DoesNotBloat()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        storage.WriteKnowledgeFile(root.Path, "dup.md",
            """
            <!-- section:a -->
            one
            <!-- /section:a -->

            <!-- section:a -->
            two
            <!-- /section:a -->
            """);
        var before = storage.ReadKnowledgeFile(root.Path, "dup.md");
        var ex = Assert.Throws<InvalidOperationException>(
            () => storage.UpsertKnowledgeSection(root.Path, "dup.md", "a", "three"));
        Assert.Contains("REJECTED", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, storage.ReadKnowledgeFile(root.Path, "dup.md"));
    }

    [Fact]
    public void Knowledge_DeleteSection_RemovesBlock_ReturnsNoChangesWhenMissing()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        storage.WriteKnowledgeFile(root.Path, "del-section.md", "head\n\n<!-- section:to-remove -->\nbody\n<!-- /section:to-remove -->\n\ntail");
        Assert.Equal("OK", storage.DeleteKnowledgeSection(root.Path, "del-section.md", "to-remove"));
        var after = storage.ReadKnowledgeFile(root.Path, "del-section.md");
        Assert.DoesNotContain("<!-- section:to-remove -->", after);
        Assert.DoesNotContain("body", after);
        Assert.Contains("head", after);
        Assert.Contains("tail", after);
        Assert.Equal("NO_CHANGES", storage.DeleteKnowledgeSection(root.Path, "del-section.md", "to-remove"));
    }

    [Fact]
    public void Knowledge_DeleteFile_RemovesFile_ReturnsNoChangesWhenMissing()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        storage.WriteKnowledgeFile(root.Path, "to-delete.md", "content");
        Assert.True(File.Exists(Path.Combine(root.Path, "knowledge", "to-delete.md")));
        Assert.Equal("OK", storage.DeleteKnowledgeFile(root.Path, "to-delete.md"));
        Assert.False(File.Exists(Path.Combine(root.Path, "knowledge", "to-delete.md")));
        Assert.Equal("NO_CHANGES", storage.DeleteKnowledgeFile(root.Path, "to-delete.md"));
    }

    [Fact]
    public void Knowledge_Write_RejectsPathTraversal()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        Assert.Throws<ArgumentException>(() =>
            storage.WriteKnowledgeFile(root.Path, "../evil.md", "x"));
    }

    [Fact]
    public void Knowledge_ResolveKnowledgeRoot_FromRuntime_WhenToolArgumentNull()
    {
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        var storage = new NotesStorage();
        storage.WriteKnowledgeFile(null, "runtime-root-test.md", "from runtime");
        Assert.Equal("from runtime", storage.ReadKnowledgeFile(null, "runtime-root-test.md"));
    }

    [Fact]
    public void Knowledge_ResolveKnowledgeRoot_ThrowsWhenNeitherArgumentNorRuntimeNorInferableNotesFile()
    {
        AgentNotesRuntime.ClearConfiguration();
        using var clearFile = EnvVarScope.Clear("AGENT_NOTES_FILE");
        var storage = new NotesStorage();
        Assert.Throws<ArgumentException>(() =>
            storage.WriteKnowledgeFile(null, "any.md", "x"));
    }

    [Fact]
    public void Knowledge_ResolveKnowledgeRoot_InferredFromAgentNotesFile_WhenRuntimeNotLoaded()
    {
        AgentNotesRuntime.ClearConfiguration();
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        Directory.CreateDirectory(Path.Combine(root.Path, "knowledge"));
        var notesPath = Path.Combine(root.Path, "agent-notes.md");
        File.WriteAllText(notesPath, "# notes\n", Encoding.UTF8);

        using var setFile = EnvVarScope.Set("AGENT_NOTES_FILE", notesPath);
        var storage = new NotesStorage();
        storage.WriteKnowledgeFile(null, "from-inferred-root.md", "body");
        Assert.Equal("body", storage.ReadKnowledgeFile(null, "from-inferred-root.md"));
    }

    [Fact]
    public void ReadWrite_UsesAgentNotesUnderPrimaryRoot_WhenTomlConfiguredAndNotesFileUnset()
    {
        using var ws = TempWorkspace.Create();
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        Directory.CreateDirectory(Path.Combine(root.Path, "knowledge"));
        using var clearFile = EnvVarScope.Clear("AGENT_NOTES_FILE");
        var storage = new NotesStorage();
        var expectedNotes = Path.Combine(root.Path, "agent-notes.md");

        Assert.Equal("OK", storage.Write(ws.WorkspacePath, "from-toml-root"));
        Assert.Equal("from-toml-root", storage.Read(ws.WorkspacePath));
        Assert.True(File.Exists(expectedNotes));
    }

    [Fact]
    public void EndToEnd_WriteUpsertSearchRollback_WorksAndCleansState()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        Assert.Equal("OK", storage.Write(temp.WorkspacePath, "seed"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "current-task", "Build integration checks"));

        var searchJson = storage.Search(temp.WorkspacePath, "integration", 10);
        using var searchDoc = JsonDocument.Parse(searchJson);
        Assert.Equal(1, searchDoc.RootElement.GetProperty("total_matches").GetInt32());

        Assert.Equal("OK", storage.Write(temp.WorkspacePath, "mutated"));

        // ADR-027: writes no longer snapshot — seed a legacy revision holding the pre-mutation state.
        var preMutation = "seed\n\n<!-- section:current-task -->\nBuild integration checks\n<!-- /section:current-task -->\n";
        var revisionsDir = Path.Combine(Path.GetDirectoryName(temp.NotesFilePath)!, ".revisions");
        Directory.CreateDirectory(revisionsDir);
        const string seedRevision = "20260101-000000-000-write-agent-notes-md-00000000.md";
        File.WriteAllText(Path.Combine(revisionsDir, seedRevision), preMutation, Encoding.UTF8);

        var rollbackResult = storage.Rollback(temp.WorkspacePath, seedRevision);
        Assert.StartsWith("OK (", rollbackResult, StringComparison.Ordinal);
        Assert.Contains("current-task", storage.Read(temp.WorkspacePath));
    }

    [Fact]
    public void MemoryHealth_UsesWorkspaceScopeMapFromTomlWorkLocal()
    {
        using var ws = TempWorkspace.Create();
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        using var runtime = AgentNotesTestToml.InstallForRoot(root.Path);
        Directory.CreateDirectory(Path.Combine(root.Path, "knowledge", "work", "local"));
        var mapPath = Path.Combine(root.Path, "knowledge", "work", "local", "workspace-scope-map.md");
        File.WriteAllText(mapPath, $"{Path.GetFullPath(ws.WorkspacePath)} => portal\n", Encoding.UTF8);

        using var clearFile = EnvVarScope.Clear("AGENT_NOTES_FILE");
        var storage = new NotesStorage();

        const string notesContent = """
<!-- section:current-task -->
ok
<!-- /section:current-task -->
""";
        Assert.Equal("OK", storage.Write(ws.WorkspacePath, notesContent));

        var json = storage.MemoryHealth(ws.WorkspacePath, null);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("portal", doc.RootElement.GetProperty("resolved_scope").GetString());
    }

    [Fact]
    public void MemoryHealth_UsesWorkspaceScopeMapFromToml_WhenCustomRelativePath()
    {
        using var ws = TempWorkspace.Create();
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        Directory.CreateDirectory(Path.Combine(root.Path, "knowledge", "work", "custom-maps"));
        var mapPath = Path.Combine(root.Path, "knowledge", "work", "custom-maps", "my-ws-map.md");
        File.WriteAllText(mapPath, $"{Path.GetFullPath(ws.WorkspacePath)} => portal\n", Encoding.UTF8);
        SeedTestScopeAliasDefaults(root.Path);
        using var runtime = AgentNotesTestToml.Install(
            AgentNotesTestToml.Write(
                root.Path,
                scopeMap: "work/custom-maps/my-ws-map.md",
                scopeAliases: "work/local/scope-alias-map-v1.md"));

        using var clearFile = EnvVarScope.Clear("AGENT_NOTES_FILE");
        var storage = new NotesStorage();

        const string notesContent = """
<!-- section:current-task -->
ok
<!-- /section:current-task -->
""";
        Assert.Equal("OK", storage.Write(ws.WorkspacePath, notesContent));

        var json = storage.MemoryHealth(ws.WorkspacePath, null);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("portal", doc.RootElement.GetProperty("resolved_scope").GetString());
    }

    [Fact]
    public void MemoryHealth_UsesEmbeddedWorkspaceMap_WhenRuntimeNotConfigured()
    {
        AgentNotesRuntime.ClearConfiguration();
        using var ws = TempWorkspace.Create();
        using var root = LocalSettingsLoaderTests.TempKnowledgeRoot.Create();
        Directory.CreateDirectory(Path.Combine(root.Path, "knowledge", "work", "local"));
        var mapPath = Path.Combine(root.Path, "knowledge", "work", "local", "workspace-scope-map.md");
        File.WriteAllText(mapPath, $"{Path.GetFullPath(ws.WorkspacePath)} => portal\n", Encoding.UTF8);
        SeedTestScopeAliasDefaults(root.Path);
        var notesPath = Path.Combine(root.Path, "agent-notes.md");
        File.WriteAllText(notesPath, "# notes\n", Encoding.UTF8);

        using var setFile = EnvVarScope.Set("AGENT_NOTES_FILE", notesPath);
        var storage = new NotesStorage();

        const string notesContent = """
<!-- section:current-task -->
ok
<!-- /section:current-task -->
""";
        Assert.Equal("OK", storage.Write(ws.WorkspacePath, notesContent));

        var json = storage.MemoryHealth(ws.WorkspacePath, null);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("portal", doc.RootElement.GetProperty("resolved_scope").GetString());
    }

    [Fact]
    public void MemoryHealth_ReportsWarning_WhenHotContextIsTooLarge()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        var notesRoot = Path.GetDirectoryName(temp.NotesFilePath)!;
        var metaDir = Path.Combine(notesRoot, "knowledge", "META");
        Directory.CreateDirectory(metaDir);
        File.WriteAllText(Path.Combine(metaDir, "memory-architecture-v1.json"), """
            { "l0": ["active-scope"], "l0_owner": ["current-task"] }
            """);
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "memory-architecture-v1", """
            l0_manifest: knowledge/META/memory-architecture-v1.json
            """));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "active-scope", "current: door-to-singularity"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "current-task", new string('x', 7000)));

        var json = storage.MemoryHealth(temp.WorkspacePath, null);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("warning", root.GetProperty("health_level").GetString());
        Assert.True(root.GetProperty("recommend_compaction").GetBoolean());
        Assert.True(root.GetProperty("hot_context").GetProperty("chars").GetInt32() > 6000);
    }

    [Fact]
    public void ReadHotContext_LoadsL0FromMemoryArchitectureSection_WhenPresent()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        var memoryArch = """
            ## Memory Architecture v1
            ### L0: Hot State (always load)
            - custom-baseline-a
            - custom-baseline-b
            - active-scope
            - current-task
            ### L1: Operational
            - scope-door-to-singularity
            """;
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "memory-architecture-v1", memoryArch));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "custom-baseline-a", "baseline A"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "custom-baseline-b", "baseline B"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "active-scope", "current: door-to-singularity"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "current-task", "task"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "scope-current-projects", "scope body"));

        var json = storage.ReadHotContext(temp.WorkspacePath, null);
        using var doc = JsonDocument.Parse(json);
        var loaded = doc.RootElement.GetProperty("loaded_sections");
        var ids = new List<string>();
        foreach (var e in loaded.EnumerateArray())
            ids.Add(e.GetString() ?? "");

        Assert.Contains("custom-baseline-a", ids);
        Assert.Contains("custom-baseline-b", ids);
        Assert.True(ids.IndexOf("custom-baseline-a") < ids.IndexOf("active-scope"), "L0 from file should appear before scope");
    }

    [Fact]
    public void ReadHotContext_LoadsL0FromManifest_WhenSpecified()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        var notesRoot = Path.GetDirectoryName(temp.NotesFilePath)!;
        var metaDir = Path.Combine(notesRoot, "knowledge", "META");
        Directory.CreateDirectory(metaDir);

        var manifestPath = Path.Combine(metaDir, "memory-architecture-v1.json");
        File.WriteAllText(manifestPath, """
            {
              "l0": [
                "custom-baseline-a",
                "custom-baseline-b",
                "active-scope",
                "current-task"
              ]
            }
            """);

        var memoryArch = """
            ## Memory Architecture v1
            l0_manifest: knowledge/META/memory-architecture-v1.json
            ### L0: Hot State (always load)
            - THIS_SHOULD_BE_IGNORED
            - active-scope
            - current-task
            """;
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "memory-architecture-v1", memoryArch));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "custom-baseline-a", "baseline A"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "custom-baseline-b", "baseline B"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "active-scope", "current: door-to-singularity"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "current-task", "task"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "scope-current-projects", "scope body"));

        var json = storage.ReadHotContext(temp.WorkspacePath, null);
        using var doc = JsonDocument.Parse(json);
        var loaded = doc.RootElement.GetProperty("loaded_sections");
        var ids = new List<string>();
        foreach (var e in loaded.EnumerateArray())
            ids.Add(e.GetString() ?? "");

        Assert.Contains("custom-baseline-a", ids);
        Assert.Contains("custom-baseline-b", ids);
        Assert.DoesNotContain("THIS_SHOULD_BE_IGNORED", ids);
    }

    [Fact]
    public void ReadHotContext_LoadsDefaultManifest_WhenOnlyPublicStubPresent()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        var notesRoot = Path.GetDirectoryName(temp.NotesFilePath)!;
        var metaDir = Path.Combine(notesRoot, "knowledge", "META");
        Directory.CreateDirectory(metaDir);
        File.WriteAllText(Path.Combine(metaDir, "memory-architecture-v1.json"), """
            {
              "l0": ["baseline-integrity-epistemic-v1", "active-scope"],
              "l0_owner": ["current-task"]
            }
            """);

        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "memory-architecture-v1", """
            l0_manifest: knowledge/META/memory-architecture-v1.json
            """));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "baseline-integrity-epistemic-v1", "baseline"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "active-scope", "scope pointer"));

        var json = storage.ReadHotContext(temp.WorkspacePath, null);
        using var doc = JsonDocument.Parse(json);
        var ids = doc.RootElement.GetProperty("loaded_sections").EnumerateArray()
            .Select(e => e.GetString() ?? "")
            .ToList();

        Assert.Contains("baseline-integrity-epistemic-v1", ids);
        Assert.DoesNotContain("current-task", ids);
    }

    [Fact]
    public void MemoryHealth_DoesNotRequireCurrentTask_WhenNotInHotSectionIds()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        var notesRoot = Path.GetDirectoryName(temp.NotesFilePath)!;
        var metaDir = Path.Combine(notesRoot, "knowledge", "META");
        Directory.CreateDirectory(metaDir);
        File.WriteAllText(Path.Combine(metaDir, "memory-architecture-v1.json"), """
            { "l0": ["baseline-integrity-epistemic-v1", "active-scope"] }
            """);

        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "memory-architecture-v1", """
            l0_manifest: knowledge/META/memory-architecture-v1.json
            """));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "baseline-integrity-epistemic-v1", "baseline"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "active-scope", "scope"));

        var json = storage.MemoryHealth(temp.WorkspacePath, null);
        using var doc = JsonDocument.Parse(json);
        var missing = doc.RootElement.GetProperty("missing_core_sections");
        Assert.Equal(0, missing.GetArrayLength());
    }

    [Fact]
    public void RouteContext_ReturnsRelevantSectionsAndAssembledContext()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "active-scope", "current: door-to-singularity"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "current-task", "Ship release flow for MCP stack"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "scope-door-to-singularity", "Engineering release queue"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "random-notes", "Unrelated text"));

        var json = storage.RouteContext(temp.WorkspacePath, "release flow", null, maxSections: 3, maxChars: 5000);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.True(root.GetProperty("selected_count").GetInt32() >= 1);
        var assembled = root.GetProperty("assembled_context").GetString() ?? "";
        Assert.Contains("current-task", assembled);
        Assert.Contains("release", assembled, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadHotContext_LegacyActiveScopeValue_ResolvesToCanonical_LoadsLegacySectionWhenNewIdMissing()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "active-scope", "current: current-projects"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "scope-current-projects", "legacy hub body"));

        var json = storage.ReadHotContext(temp.WorkspacePath, null);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("door-to-singularity", doc.RootElement.GetProperty("active_scope").GetString());
        var content = doc.RootElement.GetProperty("content").GetString() ?? "";
        Assert.Contains("legacy hub body", content);
    }

    [Fact]
    public void ReadHotContext_ExplicitDtsAlias_ResolvesToDoorToSingularity()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();

        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "scope-door-to-singularity", "dts scope"));

        var json = storage.ReadHotContext(temp.WorkspacePath, "dts");
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("door-to-singularity", doc.RootElement.GetProperty("active_scope").GetString());
        Assert.Contains("dts scope", doc.RootElement.GetProperty("content").GetString() ?? "");
    }

    [Fact]
    public void ReadSingleSection_ReturnsOneBlock_NotFullFile()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        var bulk = new string('x', 50_000);
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "tiny", "hello"));
        Assert.Equal("OK", storage.UpsertSection(temp.WorkspacePath, "heavy", bulk));

        var json = storage.ReadSingleSection(temp.WorkspacePath, "tiny");
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("hello", doc.RootElement.GetProperty("content").GetString());
        Assert.DoesNotContain("xxxx", json);
    }

    private static int Count(string value, string token)
    {
        var matches = 0;
        var index = 0;
        while (index >= 0)
        {
            index = value.IndexOf(token, index, StringComparison.Ordinal);
            if (index < 0)
                break;
            matches++;
            index += token.Length;
        }

        return matches;
    }

    private static string[] ParseRevisionList(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement
            .EnumerateArray()
            .Select(static item => item.GetProperty("file").GetString() ?? "")
            .Where(static value => value.Length > 0)
            .ToArray();
    }

    [Fact]
    public void QueryKnowledgeTags_LookupPrefersSsot_SkipsScratch()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        var bundleRoot = temp.RootPath;
        var ops = Path.Combine(bundleRoot, "knowledge", "domains", "agent-operations");
        Directory.CreateDirectory(ops);
        File.WriteAllText(Path.Combine(ops, "playbook-a.md"), "---\ntype: Playbook\ntags: [adcm, ssot, playbook]\n---\n\n# A\n", Encoding.UTF8);
        File.WriteAllText(Path.Combine(ops, "note-b.md"), "---\ntype: Note\ntags: [adcm, research, note]\n---\n\n# B\n", Encoding.UTF8);
        var scratch = Path.Combine(bundleRoot, "knowledge", "work", "projects", "x", "scratch");
        Directory.CreateDirectory(scratch);
        File.WriteAllText(Path.Combine(scratch, "c.md"), "---\ntype: Note\ntags: [adcm]\n---\n\n\n", Encoding.UTF8);

        var json = storage.QueryKnowledgeTags(bundleRoot, "adcm");
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(2, doc.RootElement.GetProperty("total").GetInt32());
        var hits = doc.RootElement.GetProperty("hits").EnumerateArray().ToArray();
        Assert.True(hits[0].GetProperty("ssot").GetBoolean());
        Assert.Contains("playbook-a.md", hits[0].GetProperty("path").GetString(), StringComparison.Ordinal);

        var inv = storage.QueryKnowledgeTags(bundleRoot, tag: null, limit: 20);
        using var invDoc = JsonDocument.Parse(inv);
        Assert.Equal("inventory", invDoc.RootElement.GetProperty("mode").GetString());
        Assert.True(invDoc.RootElement.GetProperty("tagged_files").GetInt32() >= 2);
        Assert.True(invDoc.RootElement.GetProperty("total_tags").GetInt32() >= 1);
    }

    [Fact]
    public void QueryKnowledgeTags_Mlp_ResolveAlias_Explain_CacheHit()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        var bundleRoot = temp.RootPath;
        var ops = Path.Combine(bundleRoot, "knowledge", "domains", "agent-operations");
        Directory.CreateDirectory(ops);
        File.WriteAllText(
            Path.Combine(ops, "playbook-eq.md"),
            "---\ntype: Playbook\ntags: [equal-standing, ssot, playbook]\n---\n\n# Equal\n\nCite L0; do not rewrite.\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(ops, "note-adcm.md"),
            "---\ntype: Note\ntags: [adcm, equal-standing, research, note]\n---\n\n# ADCM\n\nRelated topic note.\n",
            Encoding.UTF8);

        var resolve = storage.QueryKnowledgeTags(
            bundleRoot,
            mode: "resolve",
            query: "ничего о нас без нас");
        using (var doc = JsonDocument.Parse(resolve))
        {
            Assert.Equal("#equal-standing", doc.RootElement.GetProperty("resolved_tag").GetString());
            Assert.Equal("alias", doc.RootElement.GetProperty("resolve_via").GetString());
        }

        var explain = storage.QueryKnowledgeTags(
            bundleRoot,
            mode: "explain",
            query: "nothing about us without us",
            includeRelated: true);
        using (var doc = JsonDocument.Parse(explain))
        {
            Assert.Equal("explain", doc.RootElement.GetProperty("mode").GetString());
            Assert.Equal("cite_ssot", doc.RootElement.GetProperty("policy").GetString());
            Assert.Contains("playbook-eq.md", doc.RootElement.GetProperty("ssot").GetProperty("path").GetString(), StringComparison.Ordinal);
            Assert.Contains("Cite L0; do not rewrite.", doc.RootElement.GetProperty("ssot").GetProperty("preview").GetString(), StringComparison.Ordinal);
            Assert.True(doc.RootElement.GetProperty("related").GetArrayLength() >= 1);
        }

        var miss = storage.QueryKnowledgeTags(bundleRoot, tag: "equal-standing", refresh: true);
        using (var doc = JsonDocument.Parse(miss))
            Assert.Equal("refresh", doc.RootElement.GetProperty("cache").GetString());

        var hit = storage.QueryKnowledgeTags(bundleRoot, tag: "equal-standing");
        using (var doc = JsonDocument.Parse(hit))
        {
            Assert.Equal("hit", doc.RootElement.GetProperty("cache").GetString());
            Assert.Equal("lookup", doc.RootElement.GetProperty("mode").GetString());
            Assert.True(doc.RootElement.GetProperty("hits")[0].GetProperty("ssot").GetBoolean());
        }

        storage.WriteKnowledgeFile(bundleRoot, "domains/agent-operations/playbook-eq.md",
            "---\ntype: Playbook\ntags: [equal-standing, ssot, playbook]\n---\n\n# Equal\n\nUpdated preview.\n",
            allowShrink: true);
        var afterWrite = storage.QueryKnowledgeTags(bundleRoot, mode: "explain", tag: "equal-standing");
        using (var doc = JsonDocument.Parse(afterWrite))
        {
            Assert.Equal("miss", doc.RootElement.GetProperty("cache").GetString());
            Assert.Contains("Updated preview.", doc.RootElement.GetProperty("ssot").GetProperty("preview").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void KnowledgeTags_ParseTags_Frontmatter_Normalizes()
    {
        // KB ADR 026 (M3): tags live in the OKF frontmatter; the legacy **Tags:** body line is gone.
        var tags = KnowledgeTags.ParseTags("---\ntype: KB\ntags: [ADCM, ssot, playbook]\n---\n\n# Title\n\nbody");
        Assert.Equal(["adcm", "playbook", "ssot"], tags);
        Assert.Equal(["adcm"], KnowledgeTags.TopicTags(tags));
        Assert.Contains("ssot", KnowledgeTags.RoleTagsOf(tags));
    }

    [Fact]
    public void OutlineKnowledgeFile_OkfMarkdownHeadings_ExtractsSectionsAndFrontmatter()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        var bundleRoot = temp.RootPath;
        var cardPath = Path.Combine(bundleRoot, "knowledge", "worlds", "demo");
        Directory.CreateDirectory(cardPath);
        var md =
            """
            ---
            type: Knowledge Card
            title: "Demo OKF Concept"
            description: "One-line summary from SharpYaml frontmatter."
            status: stable
            tags: [demo, okf]
            ---

            # Demo OKF Concept

            Intro paragraph.

            ## First Section

            Line 1 of first section.
            Line 2 of first section.

            ## Second Section

            Line 1 of second section.
            """;
        File.WriteAllText(Path.Combine(cardPath, "kb-demo.md"), md, Encoding.UTF8);

        var outlineJson = storage.OutlineKnowledgeFile(bundleRoot, "worlds/demo/kb-demo.md", previewLines: 3);
        using var doc = JsonDocument.Parse(outlineJson);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("has_section_markers").GetBoolean());
        Assert.Equal("Knowledge Card", doc.RootElement.GetProperty("frontmatter").GetProperty("type").GetString());
        Assert.Equal("One-line summary from SharpYaml frontmatter.", doc.RootElement.GetProperty("frontmatter").GetProperty("description").GetString());

        var sections = doc.RootElement.GetProperty("sections").EnumerateArray().ToArray();
        Assert.Equal(3, sections.Length);
        Assert.Equal("first-section", sections[1].GetProperty("id").GetString());
        Assert.Equal(2, sections[1].GetProperty("level").GetInt32());
        Assert.Contains("Line 1 of first section.", sections[1].GetProperty("preview").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ConceptFormatReader_Roundtrip_BuildsMarkdownFromAstAndFrontmatterAndAtlasProfile()
    {
        var original =
            """
            ---
            type: KB
            title: KB taxonomy v1
            description: '**Статус:** Accepted'
            tags: [kb, kb-taxonomy, meta, ssot]
            language: ru-RU
            contour: g
            ---

            # KB taxonomy v1

            **Статус:** Accepted

            ## Зачем один файл

            Имена папок сами по себе не объясняют смысл.

            ## Определения

            | Корень | Назначение |
            |--------|------------|
            | **`worlds/`** | Крупные контексты |
            """;

        var reader = OpenKnowledgeFormat.ConceptFormatReader.Default;
        var doc = reader.Read(original, OpenKnowledgeFormat.ConceptId.Parse("worlds/kb-taxonomy"));
        Assert.NotNull(doc.Frontmatter);

        var atlasBefore = AgentNotes.Modeling.AtlasProfile.FromDocument(doc);
        Assert.Equal(AgentNotes.Modeling.Contour.Group, atlasBefore.Contour);

        var updatedDoc = doc.TransformFrontmatter(fm => fm with
        {
            Type = "Knowledge Card",
            Status = "stable"
        });

        var statusPara = updatedDoc.Ast
            .OfType<Markdig.Syntax.ParagraphBlock>()
            .FirstOrDefault(p =>
                OpenKnowledgeFormat.ConceptDocument.ExtractInlinePlainText(p.Inline)
                    .StartsWith("Статус:", StringComparison.Ordinal));
        Assert.NotNull(statusPara);
        updatedDoc.Ast.Remove(statusPara!);

        var rebuilt = reader.Write(updatedDoc);

        Assert.Contains("type: Knowledge Card", rebuilt, StringComparison.Ordinal);
        Assert.Contains("status: stable", rebuilt, StringComparison.Ordinal);
        Assert.Contains("contour: g", rebuilt, StringComparison.Ordinal);
        Assert.Contains("## Зачем один файл", rebuilt, StringComparison.Ordinal);
        Assert.Contains("## Определения", rebuilt, StringComparison.Ordinal);
    }

    [Fact]
    public void QueryKnowledgeGraph_ValidateSlicePathMermaid_DetectsCyclesAndContourLeaks()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        var bundleRoot = temp.RootPath;
        var knowledge = Path.Combine(bundleRoot, "knowledge");
        Directory.CreateDirectory(Path.Combine(knowledge, "public"));
        Directory.CreateDirectory(Path.Combine(knowledge, "personal"));
        Directory.CreateDirectory(Path.Combine(knowledge, "adr"));

        File.WriteAllText(
            Path.Combine(knowledge, "index.md"),
            "---\nokf_version: \"0.3\"\ntitle: Test Atlas\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "public", "guide.md"),
            "---\ntype: KB\ntitle: Public Guide\ncontour: o\n---\n\nSee [secret](../personal/note.md).\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "personal", "note.md"),
            "---\ntype: Note\ntitle: Personal Note\ncontour: u\n---\n\nSee [ADR 001](../adr/001.md).\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "adr", "001.md"),
            "---\ntype: ADR\ntitle: ADR 001\nsupersedes: adr/002\n---\n\n# 001\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "adr", "002.md"),
            "---\ntype: ADR\ntitle: ADR 002\nsupersedes: adr/001\n---\n\n# 002\n",
            Encoding.UTF8);

        var validateJson = storage.QueryKnowledgeGraph(bundleRoot, mode: "validate");
        int initialConcepts;
        using (var doc = JsonDocument.Parse(validateJson))
        {
            Assert.Equal("miss", doc.RootElement.GetProperty("cache").GetString());
            Assert.True(doc.RootElement.GetProperty("conformant").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("graph_valid").GetBoolean());
            initialConcepts = doc.RootElement.GetProperty("concepts").GetInt32();
            Assert.True(initialConcepts >= 4);

            var issueCodes = doc.RootElement.GetProperty("graph_issues")
                .EnumerateArray()
                .Select(x => x.GetProperty("code").GetString())
                .ToArray();
            Assert.Contains("OKFG002", issueCodes);
            Assert.Contains("OKFG003", issueCodes);
        }

        var sliceJson = storage.QueryKnowledgeGraph(bundleRoot, mode: "slice", conceptId: "personal/note", hops: 1);
        using (var doc = JsonDocument.Parse(sliceJson))
        {
            Assert.Equal("hit", doc.RootElement.GetProperty("cache").GetString());
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var nodeIds = doc.RootElement.GetProperty("nodes")
                .EnumerateArray()
                .Select(n => n.GetProperty("id").GetString())
                .ToArray();
            Assert.Contains("public/guide", nodeIds);
            Assert.Contains("adr/001", nodeIds);
        }

        var pathJson = storage.QueryKnowledgeGraph(bundleRoot, mode: "path", conceptId: "public/guide", targetId: "adr/001");
        using (var doc = JsonDocument.Parse(pathJson))
        {
            Assert.True(doc.RootElement.GetProperty("found").GetBoolean());
            Assert.Equal(2, doc.RootElement.GetProperty("length").GetInt32());
        }

        var mermaidJson = storage.QueryKnowledgeGraph(bundleRoot, mode: "mermaid", conceptId: "personal/note", hops: 1);
        using (var doc = JsonDocument.Parse(mermaidJson))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var mermaid = doc.RootElement.GetProperty("mermaid").GetString();
            Assert.Contains("flowchart LR", mermaid, StringComparison.Ordinal);
            Assert.Contains("public/guide", mermaid, StringComparison.Ordinal);
        }

        File.WriteAllText(
            Path.Combine(knowledge, "adr", "003.md"),
            "---\ntype: ADR\ntitle: ADR 003\n---\n\n# 003\n",
            Encoding.UTF8);

        var afterNewFile = storage.QueryKnowledgeGraph(bundleRoot, mode: "validate");
        using (var doc = JsonDocument.Parse(afterNewFile))
        {
            Assert.Equal("miss", doc.RootElement.GetProperty("cache").GetString());
            Assert.Equal(initialConcepts + 1, doc.RootElement.GetProperty("concepts").GetInt32());
        }
    }

    [Fact]
    public void TypedGraphTools_ListFilterReadOutlineSlicePathAndWriteValidate_WorkWithoutSeparateGraphOrTagTools()
    {
        var toolNames = ToolCatalog.Build().Select(t => t.Name).ToArray();
        Assert.DoesNotContain("knowledge_graph", toolNames);
        Assert.DoesNotContain("knowledge_tags", toolNames);

        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        var handlers = new ToolHandlers(storage);
        var bundleRoot = temp.RootPath;
        var knowledge = Path.Combine(bundleRoot, "knowledge");
        Directory.CreateDirectory(Path.Combine(knowledge, "templates", "meta"));
        Directory.CreateDirectory(Path.Combine(knowledge, "ideas", "architecture"));

        File.WriteAllText(
            Path.Combine(knowledge, "index.md"),
            "---\nokf_version: \"0.3\"\ntitle: Typed Atlas\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "templates", "meta", "template-adr.md"),
            "---\ntype: Template\ntitle: ADR v2\nstatus: stable\ncontour: o\n---\n\n# ADR v2\n",
            Encoding.UTF8);

        var ideaContent =
            """
            ---
            type: Idea
            title: DOD without numbers
            description: Semantic decision addressing without numeric counters.
            status: stable
            contour: o
            layer: on-demand
            scope: door-to-singularity
            idea:
              domain: architecture
            implementations:
              - target: guiders
                path: /templates/meta/template-adr.md
              - target: mathics3
                path: https://github.com/Mathics3/Mathics3-scanner/pull/186
            ---

            # DOD

            ## Essence

            Address decisions by domain, object, and decision slug.

            - Bullet 1
            - Bullet 2

            ## Next
            """;

        var writeJson = handlers.Handle("write_knowledge_file", new Dictionary<string, JsonElement>
        {
            ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
            ["file_path"] = JsonSerializer.SerializeToElement("ideas/architecture/dod.md"),
            ["content"] = JsonSerializer.SerializeToElement(ideaContent),
        });
        using (var doc = JsonDocument.Parse(writeJson))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("OK", doc.RootElement.GetProperty("status").GetString());
            Assert.True(doc.RootElement.GetProperty("validation").GetProperty("ok").GetBoolean());
            Assert.Equal(0, doc.RootElement.GetProperty("validation").GetProperty("okf_errors").GetInt32());
        }
        Assert.False(handlers.IsWriteError("write_knowledge_file", writeJson));
        Assert.False(handlers.IsWriteError("write_knowledge_file", "OK"));
        Assert.True(handlers.IsWriteError("write_knowledge_file", "{\"ok\":false}"));

        var listJson = handlers.Handle("list_knowledge_files", new Dictionary<string, JsonElement>
        {
            ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
            ["type"] = JsonSerializer.SerializeToElement("Idea"),
            ["domain"] = JsonSerializer.SerializeToElement("architecture"),
            ["contour"] = JsonSerializer.SerializeToElement("o"),
            ["layer"] = JsonSerializer.SerializeToElement("on-demand"),
            ["scope"] = JsonSerializer.SerializeToElement("door-to-singularity"),
            ["status"] = JsonSerializer.SerializeToElement("stable"),
            ["edge_kind"] = JsonSerializer.SerializeToElement("Implementation"),
            ["connected_to"] = JsonSerializer.SerializeToElement("templates/meta/template-adr.md"),
            ["query"] = JsonSerializer.SerializeToElement("counters"),
            ["validate"] = JsonSerializer.SerializeToElement(true),
        });
        using (var doc = JsonDocument.Parse(listJson))
        {
            Assert.True(doc.RootElement.GetProperty("typed").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("total").GetInt32());
            var first = doc.RootElement.GetProperty("files")[0];
            Assert.Equal("Idea", first.GetProperty("type").GetString());
            Assert.Equal("architecture", first.GetProperty("domain").GetString());
            Assert.Equal("ideas/architecture/dod", first.GetProperty("id").GetString());
            Assert.Equal(2, first.GetProperty("out_degree").GetInt32());
            Assert.True(doc.RootElement.GetProperty("validation").GetProperty("graph_valid").GetBoolean());
            Assert.Equal(0, doc.RootElement.GetProperty("validation").GetProperty("errors").GetArrayLength());
        }

        var outlineJson = handlers.Handle("read_knowledge_file", new Dictionary<string, JsonElement>
        {
            ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
            ["file_path"] = JsonSerializer.SerializeToElement("ideas/architecture/dod.md"),
            ["mode"] = JsonSerializer.SerializeToElement("outline"),
        });
        using (var doc = JsonDocument.Parse(outlineJson))
        {
            var fm = doc.RootElement.GetProperty("frontmatter");
            Assert.Equal("Idea", fm.GetProperty("type").GetString());
            var outgoing = doc.RootElement.GetProperty("graph").GetProperty("outgoing").EnumerateArray().ToArray();
            Assert.Equal(2, outgoing.Length);
            Assert.Contains(outgoing, e => e.GetProperty("kind").GetString() == "Implementation" && e.GetProperty("to").GetString() == "templates/meta/template-adr");
            Assert.Contains(outgoing, e => e.GetProperty("kind").GetString() == "Implementation" && e.GetProperty("to").GetString() == "https://github.com/Mathics3/Mathics3-scanner/pull/186");
        }

        var sectionText = handlers.Handle("read_knowledge_file", new Dictionary<string, JsonElement>
        {
            ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
            ["file_path"] = JsonSerializer.SerializeToElement("ideas/architecture/dod.md"),
            ["section"] = JsonSerializer.SerializeToElement("essence"),
        });
        Assert.Contains("## Essence", sectionText, StringComparison.Ordinal);
        Assert.Contains("Address decisions by domain", sectionText, StringComparison.Ordinal);
        Assert.Contains("- Bullet 2", sectionText, StringComparison.Ordinal);
        Assert.DoesNotContain("## Next", sectionText, StringComparison.Ordinal);

        var pathJson = handlers.Handle("read_knowledge_file", new Dictionary<string, JsonElement>
        {
            ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
            ["file_path"] = JsonSerializer.SerializeToElement("ideas/architecture/dod.md"),
            ["mode"] = JsonSerializer.SerializeToElement("path"),
            ["target_path"] = JsonSerializer.SerializeToElement("templates/meta/template-adr.md"),
        });
        using (var doc = JsonDocument.Parse(pathJson))
        {
            Assert.True(doc.RootElement.GetProperty("found").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("length").GetInt32());
        }
    }

    [Fact]
    public void ListKnowledgeFiles_QueryRankingAndIncrementalCacheUpdate_RankHubsFirstAndReflectWrites()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        var bundleRoot = temp.RootPath;
        var knowledge = Path.Combine(bundleRoot, "knowledge");
        Directory.CreateDirectory(Path.Combine(knowledge, "personal", "ah-history"));
        Directory.CreateDirectory(Path.Combine(knowledge, "work", "projects", "cascade-ide"));

        File.WriteAllText(
            Path.Combine(knowledge, "index.md"),
            "---\nokf_version: \"0.3\"\ntitle: Test Atlas\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "personal", "ah-history", "ah-hot-full-00.md"),
            "---\ntype: Note\ntitle: Hot Dump\ndescription: \"PersonalCursorFolder/.cascade-ide/agent-notes.md\"\nstatus: stable\ntags: [history]\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "work", "projects", "cascade-ide", "README.md"),
            "---\ntype: Project\ntitle: CascadeIDE (cascade-ide)\ndescription: Agent IDE\nstatus: stable\nproject: cascade-ide\ntags: [cascade-ide, ssot]\n---\n",
            Encoding.UTF8);

        var firstJson = storage.ListKnowledgeFiles(bundleRoot, null, null, query: "cascade-ide", limit: 10);
        using (var doc = JsonDocument.Parse(firstJson))
        {
            Assert.Equal("miss", doc.RootElement.GetProperty("cache").GetString());
            var files = doc.RootElement.GetProperty("files");
            Assert.Equal(2, files.GetArrayLength());
            Assert.Equal("work/projects/cascade-ide/README", files[0].GetProperty("id").GetString());
            Assert.Equal("personal/ah-history/ah-hot-full-00", files[1].GetProperty("id").GetString());
        }

        var hitJson = storage.ListKnowledgeFiles(bundleRoot, null, null, query: "cascade-ide", limit: 10);
        using (var doc = JsonDocument.Parse(hitJson))
        {
            Assert.Equal("hit", doc.RootElement.GetProperty("cache").GetString());
        }

        storage.WriteKnowledgeFile(
            bundleRoot,
            "work/projects/cascade-ide/spec.md",
            "---\ntype: KB\ntitle: CascadeIDE Spec\nstatus: stable\nproject: cascade-ide\n---\n\nSee [README](README.md).\n");

        var afterWriteJson = storage.ListKnowledgeFiles(bundleRoot, null, null, query: "cascade-ide", validate: true, limit: 10);
        using (var doc = JsonDocument.Parse(afterWriteJson))
        {
            Assert.Equal("miss", doc.RootElement.GetProperty("cache").GetString());
            Assert.Equal(3, doc.RootElement.GetProperty("total").GetInt32());
            Assert.True(doc.RootElement.GetProperty("validation").GetProperty("ok").GetBoolean());
            Assert.Equal("work/projects/cascade-ide/README", doc.RootElement.GetProperty("files")[0].GetProperty("id").GetString());
        }

        var afterWriteHitJson = storage.ListKnowledgeFiles(bundleRoot, null, null, query: "cascade-ide", validate: true, limit: 10);
        using (var doc = JsonDocument.Parse(afterWriteHitJson))
        {
            Assert.Equal("hit", doc.RootElement.GetProperty("cache").GetString());
        }
    }

    [Fact]
    public void KbList_BooleanWhereFilter_SupportsAndOrNotOperatorsAndEdges()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        var handlers = new ToolHandlers(storage);
        var bundleRoot = temp.RootPath;
        var knowledge = Path.Combine(bundleRoot, "knowledge");
        Directory.CreateDirectory(Path.Combine(knowledge, "projects", "alpha"));
        Directory.CreateDirectory(Path.Combine(knowledge, "projects", "beta"));
        Directory.CreateDirectory(Path.Combine(knowledge, "adr"));

        File.WriteAllText(
            Path.Combine(knowledge, "index.md"),
            "---\nokf_version: \"0.3\"\ntitle: Bool Test\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "projects", "alpha", "README.md"),
            "---\ntype: Project\ntitle: Alpha\nstatus: stable\nstate: active\nproject: alpha\ntags: [core]\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "projects", "beta", "README.md"),
            "---\ntype: Project\ntitle: Beta\nstatus: stable\nstate: archived\nproject: beta\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "adr", "001.md"),
            "---\ntype: ADR\ntitle: Graph Filter ADR\nstatus: stable\n---\n\nSee [Alpha](../projects/alpha/README.md).\n",
            Encoding.UTF8);

        var whereEl = JsonSerializer.SerializeToElement(new
        {
            or = new object[]
            {
                new { type = "Project", state = "archived" },
                new { type = "ADR", connected_to = "projects/alpha/README", not = new { status = "deprecated" } }
            }
        });

        var json = handlers.Handle("kb_list", new Dictionary<string, JsonElement>
        {
            ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
            ["where"] = whereEl,
            ["include_fields"] = JsonSerializer.SerializeToElement(true),
        });

        using (var doc = JsonDocument.Parse(json))
        {
            Assert.True(doc.RootElement.GetProperty("typed").GetBoolean());
            var ids = doc.RootElement.GetProperty("files")
                .EnumerateArray()
                .Select(f => f.GetProperty("id").GetString()!)
                .ToArray();
            Assert.Equal(["adr/001", "projects/beta/README"], ids);
        }

        var notArchivedJson = handlers.Handle("kb_list", new Dictionary<string, JsonElement>
        {
            ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
            ["where"] = JsonSerializer.SerializeToElement(new
            {
                type = new { @in = new[] { "Project", "ADR" } },
                state = new { neq = "archived" }
            })
        });

        using (var doc = JsonDocument.Parse(notArchivedJson))
        {
            var ids = doc.RootElement.GetProperty("files")
                .EnumerateArray()
                .Select(f => f.GetProperty("id").GetString()!)
                .ToArray();
            Assert.Equal(["adr/001", "projects/alpha/README"], ids);
        }

        // Ambiguous connected_to ("README" matches both alpha/README and beta/README) throws instead of silent miss
        var ambiguousConnectedEx = Assert.Throws<ArgumentException>(() =>
            handlers.Handle("kb_list", new Dictionary<string, JsonElement>
            {
                ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
                ["connected_to"] = JsonSerializer.SerializeToElement("README")
            }));
        Assert.Contains("Ambiguous", ambiguousConnectedEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KbList_AllowedRootsAndHubDot_FilterMultiRootSubtreesProperly()
    {
        using var temp = TempWorkspace.Create();
        using var env = EnvVarScope.Set("AGENT_NOTES_FILE", temp.NotesFilePath);
        var storage = new NotesStorage();
        var handlers = new ToolHandlers(storage);
        var bundleRoot = temp.RootPath;
        var knowledge = Path.Combine(bundleRoot, "knowledge");
        Directory.CreateDirectory(Path.Combine(knowledge, "worlds", "w1"));
        Directory.CreateDirectory(Path.Combine(knowledge, "META"));
        Directory.CreateDirectory(Path.Combine(knowledge, "adr"));
        Directory.CreateDirectory(Path.Combine(knowledge, "work", "projects", "p1"));

        File.WriteAllText(
            Path.Combine(knowledge, "SHOWCASE.md"),
            "---\ntype: KB\ntitle: Showcase Hub\nstatus: stable\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "worlds", "w1", "README.md"),
            "---\ntype: World\ntitle: W1\nstatus: stable\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "META", "core.md"),
            "---\ntype: KB\ntitle: Meta Core\nstatus: stable\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "adr", "001.md"),
            "---\ntype: ADR\ntitle: World ADR\nstatus: stable\n---\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(knowledge, "work", "projects", "p1", "README.md"),
            "---\ntype: Project\ntitle: P1\nstatus: stable\n---\n",
            Encoding.UTF8);

        var worldJson = handlers.Handle("kb_list", new Dictionary<string, JsonElement>
        {
            ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
            ["where"] = JsonSerializer.SerializeToElement(new { id = new { exists = true } }),
            ["allowed_roots"] = JsonSerializer.SerializeToElement(new[] { "worlds", "META", "adr", "." })
        });

        using (var doc = JsonDocument.Parse(worldJson))
        {
            var ids = doc.RootElement.GetProperty("files")
                .EnumerateArray()
                .Select(f => f.GetProperty("id").GetString()!)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(["META/core", "SHOWCASE", "adr/001", "worlds/w1/README"], ids);
            Assert.Equal(4, doc.RootElement.GetProperty("total").GetInt32());
        }

        var hubJson = handlers.Handle("kb_list", new Dictionary<string, JsonElement>
        {
            ["knowledge_path"] = JsonSerializer.SerializeToElement(bundleRoot),
            ["subdir"] = JsonSerializer.SerializeToElement("."),
            ["where"] = JsonSerializer.SerializeToElement(new { id = new { exists = true } })
        });

        using (var doc = JsonDocument.Parse(hubJson))
        {
            Assert.True(doc.RootElement.GetProperty("hub").GetBoolean());
            var ids = doc.RootElement.GetProperty("files")
                .EnumerateArray()
                .Select(f => f.GetProperty("id").GetString()!)
                .ToArray();
            Assert.Equal(["SHOWCASE"], ids);
        }
    }

    private sealed class TempWorkspace : IDisposable
    {
        private TempWorkspace(string rootPath, string workspacePath, string notesFilePath)
        {
            RootPath = rootPath;
            WorkspacePath = workspacePath;
            NotesFilePath = notesFilePath;
        }

        internal string RootPath { get; }
        internal string WorkspacePath { get; }
        internal string NotesFilePath { get; }

        internal static TempWorkspace Create()
        {
            var root = Path.Combine(Path.GetTempPath(), "AgentNotesMcpTests", Guid.NewGuid().ToString("N"));
            var workspace = Path.Combine(root, "workspace");
            Directory.CreateDirectory(workspace);
            var notesDir = Path.Combine(root, "notes");
            Directory.CreateDirectory(notesDir);
            SeedTestScopeAliasDefaults(root);
            var notesFile = Path.Combine(notesDir, "agent-notes.md");
            return new TempWorkspace(root, workspace, notesFile);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootPath))
                    Directory.Delete(RootPath, recursive: true);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to cleanup test temp directory: {RootPath}", ex);
            }
        }
    }

    private sealed class EnvVarScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;

        private EnvVarScope(string name, string? previous)
        {
            _name = name;
            _previous = previous;
        }

        internal static EnvVarScope Set(string name, string value)
        {
            var previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
            return new EnvVarScope(name, previous);
        }

        internal static EnvVarScope Clear(string name)
        {
            var previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, null);
            return new EnvVarScope(name, previous);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }
}
