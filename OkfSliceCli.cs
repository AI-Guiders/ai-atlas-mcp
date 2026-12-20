using System.Text;
using System.Text.Json;
using AgentNotes.Core;

namespace AgentNotesMcp;

internal static class OkfSliceCli
{
    private static readonly JsonSerializerOptions SpecJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static bool IsSliceInvocation(string[] args)
    {
        if (args.Length == 0)
            return false;

        if (args[0].Equals("slice", StringComparison.OrdinalIgnoreCase)
            || args[0].Equals("export-bundle", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return args.Any(static a =>
            a.Equals("--slice", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--export-bundle", StringComparison.OrdinalIgnoreCase));
    }

    public static int Run(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        string? specPath = null;
        string? bundleOverride = null;
        string? outOverride = null;
        string? bundleSubdirOverride = null;
        string? whereRaw = null;
        string? forbidWhereRaw = null;
        string? applyToOverride = null;
        bool? conceptsOnlyOverride = null;
        bool? failOnGraphIssuesOverride = null;
        bool? validateOkfOverride = null;

        var seeds = new List<string>();
        var includes = new List<string>();
        var excludes = new List<string>();
        var forbidRegexes = new List<string>();
        var prefixMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (i == 0 && (arg.Equals("slice", StringComparison.OrdinalIgnoreCase)
                           || arg.Equals("export-bundle", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            switch (arg.ToLowerInvariant())
            {
                case "-h":
                case "--help":
                    PrintHelp();
                    return 0;

                case "--slice":
                case "--export-bundle":
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                        specPath = args[++i];
                    break;

                case "--spec":
                    specPath = RequireNext(args, ref i, "--spec");
                    break;

                case "--bundle":
                case "--source-bundle":
                    bundleOverride = RequireNext(args, ref i, arg);
                    break;

                case "--out":
                case "--output-dir":
                    outOverride = RequireNext(args, ref i, arg);
                    break;

                case "--bundle-subdir":
                    bundleSubdirOverride = RequireNext(args, ref i, arg);
                    break;

                case "--where":
                    whereRaw = RequireNext(args, ref i, arg);
                    break;

                case "--seed":
                    seeds.Add(RequireNext(args, ref i, arg));
                    break;

                case "--include":
                    includes.Add(RequireNext(args, ref i, arg));
                    break;

                case "--exclude":
                    excludes.Add(RequireNext(args, ref i, arg));
                    break;

                case "--map-prefix":
                    var pair = RequireNext(args, ref i, arg);
                    var eq = pair.IndexOf('=');
                    if (eq <= 0 || eq == pair.Length - 1)
                        return FailUsage($"--map-prefix expects 'from=to', got '{pair}'.");
                    prefixMap[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
                    break;

                case "--concepts-only":
                    conceptsOnlyOverride = true;
                    break;

                case "--forbid-where":
                    forbidWhereRaw = RequireNext(args, ref i, arg);
                    break;

                case "--forbid-regex":
                    forbidRegexes.Add(RequireNext(args, ref i, arg));
                    break;

                case "--apply-to":
                    applyToOverride = RequireNext(args, ref i, arg);
                    break;

                case "--no-fail-graph-issues":
                    failOnGraphIssuesOverride = false;
                    break;

                case "--no-validate":
                    validateOkfOverride = false;
                    break;

                default:
                    return FailUsage($"Unknown slice option: '{arg}'. Pass --help for usage.");
            }
        }

        try
        {
            OkfBundleSliceSpec spec;
            string baseDir;

            if (!string.IsNullOrWhiteSpace(specPath))
            {
                var fullSpecPath = Path.GetFullPath(specPath);
                if (!File.Exists(fullSpecPath))
                {
                    Console.Error.WriteLine($"Slice spec file not found: {fullSpecPath}");
                    return 2;
                }

                baseDir = Path.GetDirectoryName(fullSpecPath) ?? Directory.GetCurrentDirectory();
                var rawSpec = File.ReadAllText(fullSpecPath, Encoding.UTF8);
                spec = JsonSerializer.Deserialize<OkfBundleSliceSpec>(rawSpec, SpecJsonOptions)
                    ?? throw new InvalidOperationException($"Failed to parse slice spec '{fullSpecPath}'.");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(bundleOverride) || string.IsNullOrWhiteSpace(outOverride))
                    return FailUsage("Either --spec <slice.json> or both --bundle <dir> and --out <dir> are required.");

                baseDir = Directory.GetCurrentDirectory();
                spec = new OkfBundleSliceSpec
                {
                    SourceBundle = bundleOverride,
                    OutputDir = outOverride
                };
            }

            if (!string.IsNullOrWhiteSpace(bundleOverride))
                spec = spec with { SourceBundle = bundleOverride };
            if (!string.IsNullOrWhiteSpace(outOverride))
                spec = spec with { OutputDir = outOverride };
            if (bundleSubdirOverride is not null)
                spec = spec with { BundleSubdir = bundleSubdirOverride };
            if (whereRaw is not null)
                spec = spec with { Where = ParseJsonObject(whereRaw, "--where") };
            if (forbidWhereRaw is not null)
                spec = spec with { ForbidFrontmatter = ParseJsonObject(forbidWhereRaw, "--forbid-where") };
            if (seeds.Count > 0)
                spec = spec with { ClosureSeeds = MergeLists(spec.ClosureSeeds, seeds) };
            if (includes.Count > 0)
                spec = spec with { IncludeGlobs = MergeLists(spec.IncludeGlobs, includes) };
            if (excludes.Count > 0)
                spec = spec with { ExcludeGlobs = MergeLists(spec.ExcludeGlobs, excludes) };
            if (prefixMap.Count > 0)
            {
                var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (spec.PathPrefixMap is not null)
                {
                    foreach (var kv in spec.PathPrefixMap)
                        merged[kv.Key] = kv.Value;
                }
                foreach (var kv in prefixMap)
                    merged[kv.Key] = kv.Value;
                spec = spec with { PathPrefixMap = merged };
            }
            if (conceptsOnlyOverride.HasValue)
                spec = spec with { ConceptsOnly = conceptsOnlyOverride.Value };
            if (failOnGraphIssuesOverride.HasValue)
                spec = spec with { FailOnGraphIssues = failOnGraphIssuesOverride.Value };
            if (validateOkfOverride.HasValue)
                spec = spec with { ValidateOkf = validateOkfOverride.Value };
            if (forbidRegexes.Count > 0)
            {
                var rules = spec.ForbidRegexes is not null
                    ? new List<OkfForbiddenRegexRule>(spec.ForbidRegexes)
                    : [];
                rules.Add(new OkfForbiddenRegexRule(Name: "cli_forbid_regex", Patterns: forbidRegexes));
                spec = spec with { ForbidRegexes = rules };
            }
            if (!string.IsNullOrWhiteSpace(applyToOverride))
                spec = spec with { ApplyToDir = applyToOverride };

            var storage = new NotesStorage();
            var reportJson = storage.SliceBundle(spec, out var ok, baseDir);
            Console.Out.WriteLine(reportJson);
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static string RequireNext(string[] args, ref int index, string flag)
    {
        if (index + 1 >= args.Length)
            throw new ArgumentException($"Missing value after {flag}.");
        return args[++index];
    }

    private static JsonElement ParseJsonObject(string raw, string flag)
    {
        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException($"{flag} must be a JSON object.");
        return doc.RootElement.Clone();
    }

    private static IReadOnlyList<string> MergeLists(IReadOnlyList<string>? existing, List<string> added)
    {
        if (existing is not { Count: > 0 })
            return added;
        var merged = new List<string>(existing.Count + added.Count);
        merged.AddRange(existing);
        merged.AddRange(added);
        return merged;
    }

    private static int FailUsage(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }

    private static void PrintHelp()
    {
        Console.Out.WriteLine(
            """
            Usage:
              AgentNotesMcp slice --spec <slice.json> [--out <dir>] [--apply-to <targetCheckoutDir>]
              AgentNotesMcp slice --bundle <sourceBundle> --out <outputDir> [options]

            Options:
              --spec <file.json>         Load declarative OKF slice specification JSON (comments allowed)
              --bundle <dir>             Source OKF bundle directory or repository root
              --out <dir>                Staging/output directory to materialize
              --bundle-subdir <subdir>   Optional bundle subdirectory inside --out (e.g. knowledge, research)
              --where <json>             OKF graph ConceptFilter JSON object
              --seed <conceptIdOrPath>   Restrict concepts to prerequisite DAG closure of seed(s) (repeatable)
              --include <glob>           Include bundle-relative path glob (repeatable)
              --exclude <glob>           Exclude bundle-relative path glob (repeatable)
              --map-prefix <from=to>     Rewrite bundle-relative path prefix (repeatable)
              --concepts-only            Export only OKF concepts and bundle manifest (index.md / profile.json)
              --forbid-where <json>      Fail leak gate if any exported concept matches this frontmatter filter
              --forbid-regex <regex>     Fail leak gate if any exported .md file matches regex (repeatable)
              --no-fail-graph-issues     Do not fail exit code on dangling cross-slice graph links
              --no-validate              Skip OKF validation gate on output bundle
              --apply-to <dir>           Sync materialized top-level entries into target checkout (preserves .git)
            """);
    }
}
