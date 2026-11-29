#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Xml.Linq;
using WitcherScriptMerger;
using WitcherScriptMerger.BlobMerging;
using WitcherScriptMerger.FileIndex;
using WitcherScriptMerger.Inventory;
using WitcherScriptMerger.LoadOrder;
using WitcherScriptMerger.Merging;

namespace SMRCli;

internal sealed class MergeConfig
{
    public string MergerDir { get; set; } = "";
    public List<string> Targets { get; set; } = new();
    public List<MergeDecision> Decisions { get; set; } = new();
    public List<PostEdit> PostEdits { get; set; } = new();
}

internal sealed class MergeDecision
{
    public string Contains { get; set; } = "";
    public string Use { get; set; } = "first"; // first | second | file
    public string File { get; set; } = "";
}

internal sealed class PostEdit
{
    public string Output { get; set; } = "";
    public string SourceFile { get; set; } = "";
}

internal sealed class CliSettings : IEngineSettings
{
    private readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);

    public CliSettings(string path)
    {
        foreach (var e in XDocument.Load(path).Root!.Elements("add"))
        {
            var key = (string?)e.Attribute("key");
            if (key != null) values[key] = (string?)e.Attribute("value") ?? "";
        }
    }

    public string Get(string key) => values.TryGetValue(key, out var v) ? v : "";

    public T Get<T>(string key)
    {
        var raw = Get(key);
        if (typeof(T) == typeof(string)) return (T)(object)raw;
        if (typeof(T) == typeof(bool)) return (T)(object)(raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1");
        if (typeof(T) == typeof(int)) return (T)(object)(int.TryParse(raw, out var i) ? i : 0);
        return (T)Convert.ChangeType(raw, typeof(T));
    }
}

internal sealed class CliHost : IEngineHost, IMergeWorkflowHost
{
    public CliHost(IEngineSettings settings, string appDir) { Settings = settings; AppDir = appDir; }
    public IEngineSettings Settings { get; }
    public string AppDir { get; }
    public string MergedBundleContentDirectory => Path.Combine(AppDir, "Merged Bundle Content");

    public void ShowMessage(string m) => Console.WriteLine("[msg] " + m);
    public void ShowWarning(string m, string t) => Console.WriteLine("[warn:" + t + "] " + m);
    public void ShowError(string m) => Console.WriteLine("[error] " + m);
    public string? RetrieveMergedModName() => Settings.Get("MergedModName");
    public void LoadOrderFileChanged() { }
    public bool ValidateScriptsDirectory() => true;
    public bool ConfirmRemoveSelectedMerges() => true;
    public EditedMergeOutputChoice ConfirmEditedMergeOutputs(IReadOnlyList<string> paths, string backupDirectory) => EditedMergeOutputChoice.Delete;
    public Action<string, string> CreateProgressReporter() => (phase, path) => Console.WriteLine("[progress] " + phase + (string.IsNullOrEmpty(path) ? "" : " :: " + path));
    public Task<bool> RunBlobRemovalAsync(Action removal) { removal(); return Task.FromResult(true); }
    public void RepackBundle(string bundlePath) { }
    public void RefreshTrees() { }
    public int PackBundle(string sourceDirectory, string outputDirectory) => 0;
    public int GenerateMetadata(string bundleDirectory) => 0;

    // No KDiff3 in automation. All conflicting definitions are resolved by merge-config.json.
    public int RunTextMerge(FileMerger.MergeSource first, FileMerger.MergeSource second, FileInfo? vanillaFile, string outputPath, bool followFileLinks)
        => Program.DecideMerge(first, second, outputPath);
}

internal static class Program
{
    private static MergeConfig config = new();
    private static string configDir = AppContext.BaseDirectory;

    internal static int DecideMerge(FileMerger.MergeSource first, FileMerger.MergeSource second, string outputPath)
    {
        string identity = (first.Name ?? "") + " " + (second.Name ?? "");
        string choice = "first";
        string? file = null;

        foreach (var d in config.Decisions)
        {
            if (!string.IsNullOrWhiteSpace(d.Contains) &&
                identity.IndexOf(d.Contains, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                choice = d.Use;
                file = string.IsNullOrWhiteSpace(d.File) ? null : Resolve(d.File);
                break;
            }
        }

        string source;
        if (choice.Equals("second", StringComparison.OrdinalIgnoreCase))
            source = second.TextFile.FullName;
        else if (choice.Equals("file", StringComparison.OrdinalIgnoreCase) && file != null && File.Exists(file))
            source = file;
        else
            source = first.TextFile.FullName;

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, File.ReadAllText(source));
        Console.WriteLine($"[decision] {choice} <- {Path.GetFileName(source)} :: {identity}");
        return 0;
    }

    private static void DumpConflicts(ScriptMergeRequest request)
    {
        var sources = BlobMergeWorkspace.Discover(request.ModsDirectory, request.Settings,
            new ModIoDiscovery(request.ConfiguredModIoDirectory, request.ModIoConfigPath).Discover(),
            request.MergedModName);
        var preparedScan = request.Plan.BlobConflicts.Select(f => f.MergePreflight).FirstOrDefault(f => f != null);
        LoadedBlobMerge loaded;
        if (preparedScan != null)
        {
            var candidate = preparedScan.PrepareExecution(request.Plan.Sources, sources, request.Settings);
            if (candidate != null && WasLoadedFor(request, candidate)) loaded = candidate;
            else loaded = LoadWorkspace(request, sources);
        }
        else loaded = LoadWorkspace(request, sources);

        var prepared = BlobMergePlanning.PrepareMinimalSelection(loaded, request.RelatedConflicts,
            (phase, path) => Console.WriteLine("[plan] " + phase + (string.IsNullOrEmpty(path) ? "" : " :: " + path)));
        var plan = prepared.Plan;
        Console.WriteLine($"PLAN needsCompilation={plan.NeedsCompilation} files={plan.Files.Count} conflicts={plan.Conflicts.Count} decisions={plan.Decisions?.Count ?? 0} included={string.Join(",", plan.IncludedMods)}");
        foreach (var f in plan.Files)
            Console.WriteLine($"PLANFILE path={f.Path} compile={f.Compile} owners={string.Join(",", f.Owners)}");
        foreach (var d in plan.Decisions ?? Array.Empty<MergeConflict>())
            Console.WriteLine($"DECISION key={d.Key} options={string.Join(" | ", d.Options.Select(o => o.Mod))}");
        foreach (var c in plan.Conflicts)
        {
            Console.WriteLine($"\nCONFLICT {c.Key}");
            Console.WriteLine("  ORIGINAL:\n" + Indent(c.Original ?? "<none>"));
            for (int i = 0; i < c.Options.Count; i++)
                Console.WriteLine($"  OPTION {i} id={c.Options[i].Id} mod={c.Options[i].Mod}\n" + Indent(c.Options[i].Source));
        }

        string preview = Path.Combine(AppContext.BaseDirectory, "smr-preview");
        if (Directory.Exists(preview)) Directory.Delete(preview, true);
        Directory.CreateDirectory(preview);
        foreach (var f in plan.Files)
        {
            string dest = Path.Combine(preview, f.Path.Replace('\\', '/'));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllText(dest, f.Source);
        }
        string compiler = Path.Combine(request.InventoryPath, "..", "Tools", "WSCompiler", "WSCompiler.exe");
        compiler = Path.GetFullPath(compiler);
        if (File.Exists(compiler))
        {
            var psi = new ProcessStartInfo(compiler, $"check --scripts \"{preview}\" --vanilla \"{request.VanillaDirectory}\" --json")
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(180000);
            Console.WriteLine($"WSCHECK exit={p.ExitCode}\n{stdout}");
            if (!string.IsNullOrEmpty(stderr)) Console.WriteLine("WSCHECK stderr: " + stderr);
        }
        else Console.WriteLine("WSCHECK unavailable: " + compiler);
    }

    private static LoadedBlobMerge LoadWorkspace(ScriptMergeRequest request, IReadOnlyList<BlobMergeSource> sources)
        => BlobMergeWorkspace.Load(request.ModsDirectory, request.VanillaDirectory, request.LoadOrderPath, sources,
            request.Settings, request.Plan.Sources, request.InventoryPath, request.MergedModName,
            progress: (phase, path) => Console.WriteLine("[load] " + phase + (string.IsNullOrEmpty(path) ? "" : " :: " + path)));

    private static bool WasLoadedFor(ScriptMergeRequest r, LoadedBlobMerge l)
        => l.VanillaDirectory.Equals(r.VanillaDirectory, StringComparison.OrdinalIgnoreCase)
        && l.SettingsPath.Equals(r.LoadOrderPath, StringComparison.OrdinalIgnoreCase)
        && string.Equals(l.InventoryPath, r.InventoryPath, StringComparison.OrdinalIgnoreCase)
        && l.LooseModName.Equals(r.MergedModName, StringComparison.OrdinalIgnoreCase);

    private static string Indent(string text) => string.Join("\n", text.Split('\n').Select(line => "    " + line));

    private static string Resolve(string path) => Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(configDir, path));

    private static int Main(string[] args)
    {
        string configPath = args.Length > 2 ? args[2] : Path.Combine(AppContext.BaseDirectory, "merge-config.json");
        if (File.Exists(configPath))
        {
            config = JsonSerializer.Deserialize<MergeConfig>(File.ReadAllText(configPath), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                AllowTrailingCommas = true,
                ReadCommentHandling = JsonCommentHandling.Skip
            }) ?? new MergeConfig();
            configDir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        }

        string appDir = args.Length > 1 && Directory.Exists(args[1])
            ? Path.GetFullPath(args[1])
            : string.IsNullOrWhiteSpace(config.MergerDir) ? AppContext.BaseDirectory : Path.GetFullPath(config.MergerDir);
        Directory.SetCurrentDirectory(appDir);

        string settingsPath = Path.Combine(appDir, "ScriptMergerRemastered.settings.xml");
        if (!File.Exists(settingsPath)) { Console.Error.WriteLine("Settings not found: " + settingsPath); return 2; }
        var settings = new CliSettings(settingsPath);
        string game = settings.Get("GameDirectory");
        string mods = settings.Get("ModsDirectory");
        if (string.IsNullOrWhiteSpace(mods)) mods = Path.Combine(game, "Mods");
        string vanilla = Path.Combine(game, "content", "content0", "scripts");
        var host = new CliHost(settings, appDir);

        var paths = GamePaths.ForFolders(game, mods, vanilla);
        var session = MergeSession.ForGame(paths);
        session.LoadOrder = new CustomLoadOrder(host);
        session.LoadInventory();

        string cacheDir = Path.Combine(appDir, "Data", "Blob Merges", "Cache");
        var index = new ModFileIndex(paths, host, null, null, cacheDir, () => session.LoadOrder!);
        var done = new ManualResetEventSlim(false);
        Exception? error = null;
        index.BuildAsync(true, true, (_, _) => { }, (_, e) => { error = e.Error; done.Set(); });
        done.Wait();
        if (error != null) throw error;
        session.Scan = index;
        session.MarkScanCurrent();

        Console.WriteLine($"Scan: mods={index.ModCount} scripts={index.ScriptCount} blobs={index.BlobCount} conflicts={index.Conflicts.Count()}");
        var groups = LinkedBlobMergeGroup.Create(index.Conflicts,
            names => index.MergePreflight!.Inspect(names), index.MergePreflight!.VanillaDirectory);
        foreach (var g in groups)
            Console.WriteLine($"GROUP {g.Label} avail={g.Readiness.Available} conflicts={g.Conflicts.Length} mods={string.Join(",", g.Conflicts.SelectMany(c => c.Mods.Select(m => m.Name)).Distinct(StringComparer.OrdinalIgnoreCase))}");

        var targets = config.Targets ?? new List<string>();
        var selected = targets.Count == 0
            ? groups.Where(g => g.Readiness.Available).ToList()
            : groups.Where(g => targets.Any(t => g.Conflicts.Any(c => c.Mods.Any(m => m.Name.Equals(t, StringComparison.OrdinalIgnoreCase)))
                || (g.Readiness.BlobInputs ?? Array.Empty<string>()).Any(b => b.Equals(t, StringComparison.OrdinalIgnoreCase)))).ToList();
        Console.WriteLine("Selected groups: " + selected.Count);

        var selections = selected.Select(g => new MergeSelection(g.Label, g.Conflicts.FirstOrDefault(),
            Categories.PrecompiledScript, false, null, true, g.Conflicts, g.Readiness.Available,
            Array.Empty<MergeSelectionSource>())).ToList();
        var plan = ScriptMergeService.Plan(selections, session.Inventory!.Merges);
        Console.WriteLine($"Plan blobConflicts={plan.BlobConflicts.Count} sources={plan.Sources.Count} rebuild={plan.RebuildExisting}");

        string mode = args.Length > 0 ? args[0] : "scan";
        if (mode == "delete-merges")
        {
            var deletion = new MergeDeletionService(session, host);
            deletion.DeleteAsync(session.Inventory!.Merges.ToList(), deleteAll: true).GetAwaiter().GetResult();
            Console.WriteLine("Deleted all registered merges.");
            return 0;
        }

        if (mode == "conflicts" || mode == "merge")
        {
            var refusal = ScriptMergeService.FindWriteRefusal(plan, selections, host.RetrieveMergedModName()!, session.Inventory.Merges, paths, session.LoadOrder);
            if (refusal != null) { Console.Error.WriteLine("Refusal: " + refusal.Kind + " " + refusal.Name); return 1; }
            var service = new ScriptMergeService(session, host);
            if (!service.CanStart()) { Console.Error.WriteLine("Cannot start merge"); return 1; }
            var request = service.Prepare(plan);
            if (request == null) { Console.Error.WriteLine("Prepare failed"); return 1; }
            if (mode == "conflicts") { DumpConflicts(request); return 0; }

            var applied = ScriptMergeService.Apply(request,
                (phase, path) => Console.WriteLine("[apply] " + phase + (string.IsNullOrEmpty(path) ? "" : " :: " + path)),
                path => Console.WriteLine("[path] " + path), host.RunTextMerge);
            if (applied != null)
            {
                foreach (var edit in config.PostEdits ?? new List<PostEdit>())
                {
                    string src = Resolve(edit.SourceFile);
                    string dest = Path.Combine(request.ModsDirectory, request.MergedModName, "content", "scripts",
                        edit.Output.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(src) && File.Exists(dest))
                    {
                        File.Copy(src, dest, true);
                        Console.WriteLine("[postedit] " + edit.Output + " <- " + edit.SourceFile);
                    }
                }
            }
            var consumed = service.Finish(applied);
            Console.WriteLine("Merge applied. consumed=" + (consumed == null ? "null" : string.Join(",", consumed)));
            return applied == null ? 1 : 0;
        }

        Console.WriteLine("Dry run. Modes: scan | conflicts | merge");
        return 0;
    }
}
