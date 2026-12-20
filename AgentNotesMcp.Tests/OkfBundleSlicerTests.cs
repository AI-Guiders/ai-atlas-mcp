using System.Text;
using System.Text.Json;
using AgentNotes.Core;

namespace AgentNotesMcp.Tests;

public sealed class OkfBundleSlicerTests
{
    [Fact]
    public void SliceBundle_FiltersByAstFrontmatter_RewritesPathPrefixes_SlicesSections_BlocksBrokenFrontmatter_AndSyncsPreservingGit()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "okf-slicer-" + Guid.NewGuid().ToString("N"));
        var srcRepo = Path.Combine(tempRoot, "source-repo");
        var srcBundle = Path.Combine(srcRepo, "knowledge");
        var outDir = Path.Combine(tempRoot, "dist-group");
        var gitTarget = Path.Combine(tempRoot, "group-checkout");

        Directory.CreateDirectory(srcBundle);
        Directory.CreateDirectory(Path.Combine(gitTarget, ".git"));
        File.WriteAllText(Path.Combine(gitTarget, ".git", "HEAD"), "ref: refs/heads/main\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(gitTarget, "stale-old-file.md"), "should stay if unmanaged", new UTF8Encoding(false));
        Directory.CreateDirectory(Path.Combine(gitTarget, "knowledge"));
        File.WriteAllText(Path.Combine(gitTarget, "knowledge", "legacy-v1.md"), "no frontmatter legacy", new UTF8Encoding(false));

        try
        {
            // 1. Source bundle index.md
            WriteUtf8(Path.Combine(srcBundle, "index.md"),
                """
                ---
                okf_version: "0.3"
                title: "Test Canon Bundle"
                ---
                """);

            // 2. Hot section source + required manifest + include list
            WriteUtf8(Path.Combine(srcRepo, "notes.md"),
                """
                <!-- section:core-a -->
                Core rule A
                <!-- /section:core-a -->

                <!-- section:private-b -->
                Secret personal note B
                <!-- /section:private-b -->
                """);
            WriteUtf8(Path.Combine(srcBundle, "published-sections.include"), "core-a\n");
            WriteUtf8(Path.Combine(srcBundle, "arch.json"), """{ "l0": ["core-a"] }""");

            // 3. Public/group concept (contour: g)
            WriteUtf8(Path.Combine(srcBundle, "domains", "guide.md"),
                """
                ---
                type: Playbook
                title: Team Guide
                status: stable
                contour: g
                ---

                # Team Guide

                 Note: code block teaching `contour: u` in body must NOT fail frontmatter gate!
                ```yaml
                contour: u
                ```
                """);

            // 4. Personal concept (contour: u) under work/projects/sscad -> MUST be excluded by `where`!
            WriteUtf8(Path.Combine(srcBundle, "work", "projects", "sscad", "README.md"),
                """
                ---
                type: Project
                title: Internal CAD
                status: stable
                contour: u
                ---

                Path D:\SSCADRepo
                """);

            // 5. Exportable project under door-to-singularity -> mapped to aiguiders-open, plus scratch transcript to exclude
            WriteUtf8(Path.Combine(srcBundle, "work", "projects", "door-to-singularity", "cdp", "README.md"),
                """
                ---
                type: Project
                title: CDP
                status: stable
                contour: g
                ---

                Clean relative path `open/cdp-mcp`.
                """);

            WriteUtf8(Path.Combine(srcBundle, "work", "projects", "door-to-singularity", "cdp", "scratch", "dump.transcript.md"),
                """
                ---
                type: Checkpoint
                title: Raw Dump
                status: draft
                ---

                Source C:\Users\dkara\dump.jsonl
                """);

            // 6. Malformed YAML frontmatter with `contour: u` -> MUST NEVER bypass `where` as an untyped file!
            WriteUtf8(Path.Combine(srcBundle, "work", "projects", "door-to-singularity", "broken-private.md"),
                """
                ---
                type: Note
                description: Broken unquoted colon `foo`: bar
                contour: u
                ---

                Private body that had broken YAML!
                """);

            // 7. Router with one valid link and one excluded private link
            WriteUtf8(Path.Combine(srcBundle, "router.md"),
                """
                ---
                type: Router
                title: Main Router
                status: stable
                ---

                Intro

                ## Public Route
                See `knowledge/domains/guide.md`.

                ## Private Route
                See `knowledge/work/projects/sscad/README.md`.
                """);

            var specJson =
                """
                {
                  // Declarative slice spec with comments
                  "source_bundle": "source-repo",
                  "output_dir": "dist-group",
                  "bundle_subdir": "knowledge",
                  "where": {
                    "not": {
                      "contour": { "in": ["u", "u-human", "u-ai"] }
                    }
                  },
                  "exclude_globs": [
                    "**/scratch/",
                    "*.include",
                    "arch.json"
                  ],
                  "path_prefix_map": {
                    "work/projects/door-to-singularity": "work/projects/aiguiders-open"
                  },
                  "section_slices": [
                    {
                      "source_file": "source-repo/notes.md",
                      "target_file": "notes.md",
                      "include_sections_from": "source-repo/knowledge/published-sections.include",
                      "required_sections_json_file": "source-repo/knowledge/arch.json",
                      "required_sections_json_property": "l0"
                    }
                  ],
                  "prune_dangling_section_links_in": [
                    "router.md"
                  ],
                  "forbid_frontmatter": {
                    "contour": { "in": ["u", "u-human", "u-ai"] }
                  },
                  "forbid_regexes": [
                    {
                      "name": "windows_drive_path",
                      "patterns": ["[A-Za-z]:\\\\"]
                    }
                  ],
                  "apply_to_dir": "group-checkout"
                }
                """;

            var specPath = Path.Combine(tempRoot, "group.slice.json");
            WriteUtf8(specPath, specJson);

            var exitCode = OkfSliceCli.Run(["slice", "--spec", specPath]);
            Assert.Equal(0, exitCode);

            // Verify synced gitTarget preserved .git, removed legacy-v1.md, mapped prefix, and dropped private/scratch/broken files
            Assert.True(File.Exists(Path.Combine(gitTarget, ".git", "HEAD")));
            Assert.False(File.Exists(Path.Combine(gitTarget, "knowledge", "legacy-v1.md")));
            Assert.True(File.Exists(Path.Combine(gitTarget, "knowledge", "index.md")));
            Assert.True(File.Exists(Path.Combine(gitTarget, "knowledge", "work", "projects", "aiguiders-open", "cdp", "README.md")));
            Assert.False(File.Exists(Path.Combine(gitTarget, "knowledge", "work", "projects", "sscad", "README.md")));
            Assert.False(Directory.Exists(Path.Combine(gitTarget, "knowledge", "work", "projects", "aiguiders-open", "cdp", "scratch")));
            Assert.False(File.Exists(Path.Combine(gitTarget, "knowledge", "work", "projects", "aiguiders-open", "broken-private.md")));

            var slicedNotes = File.ReadAllText(Path.Combine(gitTarget, "notes.md"), Encoding.UTF8);
            Assert.Contains("Core rule A", slicedNotes, StringComparison.Ordinal);
            Assert.DoesNotContain("Secret personal note B", slicedNotes, StringComparison.Ordinal);

            var routerText = File.ReadAllText(Path.Combine(gitTarget, "knowledge", "router.md"), Encoding.UTF8);
            Assert.Contains("## Public Route", routerText, StringComparison.Ordinal);
            Assert.DoesNotContain("## Private Route", routerText, StringComparison.Ordinal);

            // Verify okf_list validates the synced checkout with 3 concepts and 0 errors
            var handlers = new ToolHandlers(new NotesStorage());
            var listJson = handlers.Handle("okf_list", new Dictionary<string, JsonElement>
            {
                ["bundle"] = JsonSerializer.SerializeToElement(gitTarget),
                ["validate"] = JsonSerializer.SerializeToElement(true)
            });
            using var doc = JsonDocument.Parse(listJson);
            Assert.Equal(3, doc.RootElement.GetProperty("total").GetInt32());
            Assert.True(doc.RootElement.GetProperty("validation").GetProperty("ok").GetBoolean());
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void OkfSliceCli_SlicesStandaloneOsnBundleByPublicationClosureSeed()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "okf-osn-slice-" + Guid.NewGuid().ToString("N"));
        var srcBundle = Path.Combine(tempRoot, "research");
        var outBundle = Path.Combine(tempRoot, "paper-slice");
        Directory.CreateDirectory(srcBundle);

        try
        {
            WriteUtf8(Path.Combine(srcBundle, "profile.json"),
                """
                {
                  "name": "osn-test",
                  "version": "0.1.0",
                  "okf_version": "0.3",
                  "types": {
                    "Claim": { "fields": { "sort": { "type": "string" } } },
                    "Publication": { "fields": { "nodes": { "type": "list" } } }
                  }
                }
                """);

            WriteUtf8(Path.Combine(srcBundle, "claims", "01-used.md"),
                "---\ntype: Claim\ntitle: Used Axiom\nstatus: stable\nsort: M\n---\n");
            WriteUtf8(Path.Combine(srcBundle, "claims", "02-unused.md"),
                "---\ntype: Claim\ntitle: Unused Claim\nstatus: stable\nsort: M\n---\n");
            WriteUtf8(Path.Combine(srcBundle, "publications", "paper.md"),
                "---\ntype: Publication\ntitle: Paper One\nstatus: stable\nnodes:\n  - claims/01-used.md\n---\n");

            var code = OkfSliceCli.Run([
                "slice",
                "--bundle", srcBundle,
                "--out", outBundle,
                "--seed", "publications/paper.md",
                "--concepts-only"
            ]);
            Assert.Equal(0, code);

            Assert.True(File.Exists(Path.Combine(outBundle, "profile.json")));
            Assert.True(File.Exists(Path.Combine(outBundle, "claims", "01-used.md")));
            Assert.True(File.Exists(Path.Combine(outBundle, "publications", "paper.md")));
            Assert.False(File.Exists(Path.Combine(outBundle, "claims", "02-unused.md")));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void WriteUtf8(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, content.Replace("\r\n", "\n") + "\n", new UTF8Encoding(false));
    }
}
