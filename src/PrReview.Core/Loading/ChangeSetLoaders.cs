using System.Diagnostics;
using System.Text.Json;
using PrReview.Core.Model;

namespace PrReview.Core.Loading;

public interface IChangeSetLoader
{
    ChangeSet Load();
}

/// <summary>
/// Loads a change set from a folder with <c>before/</c> and <c>after/</c> trees and an optional
/// <c>changeset.json</c> (repository, branch, title, description). Easy to hand-author for demos and tests.
/// </summary>
public sealed class DirectoryChangeSetLoader(string root) : IChangeSetLoader
{
    private sealed record Meta(string? Repository, string? Branch, string? Title, string? Description);

    public ChangeSet Load()
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Change set folder not found: {root}");
        var beforeDir = Path.Combine(root, "before");
        var afterDir = Path.Combine(root, "after");

        var meta = new Meta(null, null, null, null);
        var metaPath = Path.Combine(root, "changeset.json");
        if (File.Exists(metaPath))
            meta = JsonSerializer.Deserialize<Meta>(File.ReadAllText(metaPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? meta;

        var before = ReadTree(beforeDir);
        var after = ReadTree(afterDir);
        var files = new List<FileChange>();
        foreach (var path in before.Keys.Union(after.Keys).Order(StringComparer.Ordinal))
        {
            before.TryGetValue(path, out var b);
            after.TryGetValue(path, out var a);
            if (b == a) continue;
            var status = b is null ? ChangeStatus.Added : a is null ? ChangeStatus.Deleted : ChangeStatus.Modified;
            files.Add(new FileChange(path, status, b, a));
        }

        return new ChangeSet(
            meta.Repository ?? Path.GetFileName(Path.GetFullPath(root)),
            meta.Branch ?? "local",
            meta.Title,
            meta.Description,
            files);
    }

    private static Dictionary<string, string> ReadTree(string dir)
    {
        if (!Directory.Exists(dir)) return new();
        return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(
                f => Path.GetRelativePath(dir, f).Replace('\\', '/'),
                f => File.ReadAllText(f).Replace("\r\n", "\n"));
    }
}

/// <summary>
/// Loads a change set from a local git repository by comparing two refs. Uses only the local
/// <c>git</c> binary: no remote, no network, nothing posted anywhere.
/// Like a pull request, it compares the head with the point where it branched off the base
/// (the merge base), so work that landed on the base afterwards is not reported as part of the change.
/// </summary>
public sealed class GitChangeSetLoader(string repoPath, string baseRef, string headRef = "HEAD") : IChangeSetLoader
{
    public ChangeSet Load()
    {
        // Ref names can come from a CI variable that a contributor controls: never let one be read as a git option.
        if (baseRef.StartsWith('-') || headRef.StartsWith('-'))
            throw new ArgumentException("Git refs cannot start with '-'.");

        var from = MergeBase() ?? baseRef;
        var nameStatus = Git("diff", "--name-status", "--no-renames", from, headRef);
        var files = new List<FileChange>();
        foreach (var line in nameStatus.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length < 2) continue;
            var path = parts[1].Trim();
            var status = parts[0][0] switch { 'A' => ChangeStatus.Added, 'D' => ChangeStatus.Deleted, _ => ChangeStatus.Modified };
            var before = status == ChangeStatus.Added ? null : Git("show", $"{from}:{path}");
            var after = status == ChangeStatus.Deleted ? null : Git("show", $"{headRef}:{path}");
            files.Add(new FileChange(path, status, before?.Replace("\r\n", "\n"), after?.Replace("\r\n", "\n")));
        }

        var branch = Git("rev-parse", "--abbrev-ref", headRef).Trim();
        var subject = Git("log", "-1", "--format=%s", headRef).Trim();
        var body = Git("log", "-1", "--format=%b", headRef).Trim();
        return new ChangeSet(
            Path.GetFileName(Path.GetFullPath(repoPath).TrimEnd(Path.DirectorySeparatorChar)),
            branch == "HEAD" ? headRef : branch,
            string.IsNullOrWhiteSpace(subject) ? null : subject,
            string.IsNullOrWhiteSpace(body) ? null : body,
            files);
    }

    private string? MergeBase()
    {
        try { return Git("merge-base", baseRef, headRef).Trim() is { Length: > 0 } sha ? sha : null; }
        catch (InvalidOperationException) { return null; } // unrelated histories: compare the two refs directly
    }

    private string Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(repoPath);
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.quotepath=off"); // paths with non-ASCII characters come back as written
        foreach (var a in args) psi.ArgumentList.Add(a);
        // Belt and braces: never let git reach out to a remote or prompt for credentials.
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_NO_LAZY_FETCH"] = "1";

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start git.");
        // Drain stderr in the background so a chatty git cannot fill the pipe and block while we read stdout.
        var stderr = new System.Text.StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        var stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stderr.ToString().Trim()}");
        return stdout;
    }
}
