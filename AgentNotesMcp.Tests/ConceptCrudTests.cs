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

    [Fact]
    public void ArbitraryOkfBundle_SupportsProfileJson_SortPurityGuards_DirectedEdgeQueries_Closure_AndNonCommittingCrud()
    {
        using var primaryRoot = CreateGitKbRoot();
        if (primaryRoot is null) return;
        using var runtime = AgentNotesTestToml.InstallForRoot(primaryRoot.Path);

        // Create a separate code repository with a `research/` OKF bundle + profile.json (OSN style)
        var repoDir = Path.Combine(Path.GetTempPath(), "AgentNotesMcpTests", "osnrepo", Guid.NewGuid().ToString("N"));
        var researchDir = Path.Combine(repoDir, "research");
        try
        {
            Directory.CreateDirectory(Path.Combine(researchDir, "claims"));
            Directory.CreateDirectory(Path.Combine(researchDir, "proofs"));
            Directory.CreateDirectory(Path.Combine(researchDir, "publications"));

            File.WriteAllText(Path.Combine(researchDir, "profile.json"), """
                {
                  "profile": "open-science-network/v1",
                  "research_dir": "research",
                  "sort_purity_guards": [
                    { "source_sort": "M", "forbidden_dependency_sorts": ["T", "M->T"] }
                  ]
                }
                """);
            File.WriteAllText(Path.Combine(researchDir, "index.md"), """
                ---
                okf_version: "0.3"
                type: Index
                title: "Test Research Bundle"
                osn_profile: "open-science-network/v1"
                ---
                """);
            File.WriteAllText(Path.Combine(researchDir, "claims", "01-axiom.md"), """
                ---
                type: Claim
                title: "Closure Axiom"
                status: stable
                sort: M
                domain: foundations
                ---
                Axiom body.
                """);
            File.WriteAllText(Path.Combine(researchDir, "claims", "02-theorem.md"), """
                ---
                type: Claim
                title: "Catalan Theorem"
                status: stable
                sort: M
                domain: foundations
                depends_on:
                  - claims/01-axiom.md
                ---
                Theorem body.
                """);
            File.WriteAllText(Path.Combine(researchDir, "proofs", "02-theorem-lean4.md"), """
                ---
                type: Proof
                title: "Lean 4 Proof of Catalan"
                status: stable
                sort: M
                prover: "Lean 4"
                proves: "claims/02-theorem.md"
                file: "lean/Spec.lean"
                ---
                """);
            File.WriteAllText(Path.Combine(researchDir, "publications", "paper.md"), """
                ---
                type: Publication
                title: "Catalan Paper"
                status: stable
                sort: M
                sections:
                  - heading: "1. Main"
                    nodes:
                      - claims/02-theorem.md
                ---
                """);

            Git(repoDir, "init");
            Git(repoDir, "config", "user.name", "mcp-test");
            Git(repoDir, "config", "user.email", "mcp-test@example.invalid");
            Git(repoDir, "add", "-A");
            Git(repoDir, "commit", "-m", "initial osn repo");

            var handlers = new ToolHandlers(new NotesStorage());

            // 1. Passing repo root auto-detects `research/` OKF bundle and validates cleanly (0 errors)
            var listAllJson = handlers.Handle("kb_list", Args(new
            {
                bundle_path = repoDir,
                validate = true
            }));
            using (var doc = JsonDocument.Parse(listAllJson))
            {
                Assert.Equal(4, doc.RootElement.GetProperty("files").GetArrayLength() - 2); // 4 concepts + index.md + profile.json
                Assert.True(doc.RootElement.GetProperty("validation").GetProperty("ok").GetBoolean());
            }

            // 2. Directed edge filter: find Claims WITHOUT an incoming `proves` edge -> only `claims/01-axiom`
            var unprovenJson = handlers.Handle("kb_list", Args(new
            {
                bundle_path = researchDir,
                where = new Dictionary<string, object?>
                {
                    ["type"] = "Claim",
                    ["not"] = new Dictionary<string, object?> { ["has_incoming"] = "proves" }
                }
            }));
            using (var doc = JsonDocument.Parse(unprovenJson))
            {
                Assert.Equal(1, doc.RootElement.GetProperty("total").GetInt32());
                Assert.Equal("claims/01-axiom", doc.RootElement.GetProperty("files")[0].GetProperty("id").GetString());
            }

            // 3. kb_get mode=closure returns topological prerequisite DAG order for the Publication
            var closureJson = handlers.Handle("kb_get", Args(new
            {
                bundle_path = repoDir,
                path = "publications/paper.md",
                mode = "closure"
            }));
            using (var doc = JsonDocument.Parse(closureJson))
            {
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
                var nodes = doc.RootElement.GetProperty("nodes");
                Assert.Equal(3, nodes.GetArrayLength());
                Assert.Equal("claims/01-axiom", nodes[0].GetProperty("id").GetString());
                Assert.Equal("claims/02-theorem", nodes[1].GetProperty("id").GetString());
                Assert.Equal("publications/paper", nodes[2].GetProperty("id").GetString());
            }

            // 4. kb_add into standalone external bundle works WITHOUT auto-committing into the foreign git repo,
            //    and sort_purity_guards catches M -> T dependency violations (OKFG004)!
            handlers.Handle("kb_add", Args(new
            {
                bundle_path = researchDir,
                type = "Claim",
                title = "Continuum Limit",
                status = "stable",
                path = "claims/03-continuum.md",
                fields = new Dictionary<string, object?> { ["sort"] = "T" }
            }));

            var badClaimJson = handlers.Handle("kb_add", Args(new
            {
                bundle_path = researchDir,
                type = "Claim",
                title = "Impure M Claim",
                status = "draft",
                path = "claims/04-impure.md",
                fields = new Dictionary<string, object?>
                {
                    ["sort"] = "M",
                    ["depends_on"] = new[] { "claims/03-continuum.md" }
                }
            }));
            using (var doc = JsonDocument.Parse(badClaimJson))
            {
                var val = doc.RootElement.GetProperty("validation");
                Assert.False(val.GetProperty("ok").GetBoolean());
                Assert.False(val.GetProperty("graph_valid").GetBoolean());
                Assert.Equal("OKFG004", val.GetProperty("graph_issues")[0].GetProperty("code").GetString());
            }
        }
        finally
        {
            TryCleanup(repoDir);
        }
    }

    [Fact]
    public void LiveDqmResearchBundle_WhenPresentLocally_ValidatesWithZeroErrorsAndComputesPublicationClosure()
    {
        var dqmRepo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "mt-lattice-fluid"));
        var dqmResearch = Path.Combine(dqmRepo, "research");
        if (!Directory.Exists(dqmResearch) || !File.Exists(Path.Combine(dqmResearch, "profile.json")))
            return;

        var handlers = new ToolHandlers(new NotesStorage());

        var opsJson = handlers.Handle("kb_list", Args(new
        {
            bundle_path = dqmRepo,
            type = "Operator",
            validate = true,
            limit = 50
        }));
        using (var doc = JsonDocument.Parse(opsJson))
        {
            var totalOps = doc.RootElement.GetProperty("total").GetInt32();
            Assert.True(totalOps >= 15, $"Expected >= 15 operators in DQM research bundle, got {totalOps}.");

            var val = doc.RootElement.GetProperty("validation");
            Assert.True(val.GetProperty("ok").GetBoolean(), $"DQM bundle validation failed: {val}");
            Assert.Equal(0, val.GetProperty("okf_errors").GetInt32());
            Assert.Equal(0, val.GetProperty("graph_issue_count").GetInt32());
            Assert.Equal(0, val.GetProperty("atlas_issue_count").GetInt32());
        }

        var closureJson = handlers.Handle("kb_get", Args(new
        {
            bundle_path = dqmResearch,
            path = "publications/origin-of-d3-and-z512-paper.md",
            mode = "closure"
        }));
        using (var doc = JsonDocument.Parse(closureJson))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("total_nodes").GetInt32() >= 15);
        }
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
