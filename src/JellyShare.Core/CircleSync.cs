namespace JellyShare.Core;

/// <summary>Which kind of Jellyfin library a Circle library is.</summary>
public enum LibraryKind
{
    Movies,
    Shows,
}

/// <summary>A Circle library the Home server must have: its name, kind and folder.</summary>
public sealed record CircleLibrary(string Name, LibraryKind Kind, string Path);

/// <summary>What one Sync did.</summary>
/// <param name="Reprobe">.strm files the Home server must probe again: their stream format may have changed (an owner's
/// Circle bitrate cap changed, the owner replaced the file, or the title now plays from another file) or they got new
/// subtitle files, which the Home server only notices when it probes.</param>
/// <param name="VersionsWithheld">Versions not written yet because their title's own .strm is new: write again once
/// the Home server has scanned it (CircleSync.RunAsync does).</param>
/// <param name="VersionsAddedAfterScan">Versions a whole Sync wrote after scanning their new titles alone.</param>
/// <param name="LibrariesCreated">Whether a whole Sync created a Circle library.</param>
public sealed record SyncReport(
    IReadOnlyDictionary<string, MemberStatus> Members,
    int RemoteTitles,
    IReadOnlyDictionary<LibraryKind, StrmChanges> Changes,
    IReadOnlyList<string> Reprobe,
    int VersionsWithheld = 0,
    int VersionsAddedAfterScan = 0,
    bool LibrariesCreated = false)
{
    /// <summary>True when a Circle library changed on disk and needs a library scan.</summary>
    public bool Changed => Changes.Values.Any(c => c.Any);
}

/// <summary>
/// One Sync: reads every Member's Catalog, applies the Member status rules
/// (Offline keeps the last Catalog read, Revoked drops it at once), plans the Remote titles,
/// writes the Circle libraries and the Copy index, and has the Home server scan and probe what changed.
/// Knows nothing about Jellyfin itself: the Home server is an IHomeServer.
/// </summary>
public sealed class CircleSync
{
    /// <summary>Path of the playback endpoint, relative to the Home server's own address.</summary>
    public const string PlayRoute = "JellyShare/Play";

    private readonly ICatalogSource _source;
    private readonly string _dataFolder;
    private readonly PlayLinks _links;
    private readonly CatalogCache _cache;
    private readonly Func<DateTimeOffset> _clock;

    public CircleSync(ICatalogSource source, string circleRoot, string dataFolder, PlayLinks links, Func<DateTimeOffset>? clock = null)
    {
        _source = source;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _dataFolder = dataFolder;
        _links = links;
        _cache = new CatalogCache(Path.Combine(dataFolder, "catalogs"));
        Libraries =
        [
            new CircleLibrary("Circle movies", LibraryKind.Movies, Path.Combine(circleRoot, CirclePlanner.MoviesFolder)),
            new CircleLibrary("Circle shows", LibraryKind.Shows, Path.Combine(circleRoot, CirclePlanner.ShowsFolder)),
        ];
    }

    /// <summary>The Circle libraries this Sync fills; the Home server must have one library per entry.</summary>
    public IReadOnlyList<CircleLibrary> Libraries { get; }

    /// <summary>
    /// A whole Sync on a Home server. The order matters:
    /// <list type="number">
    /// <item>write the Circle libraries;</item>
    /// <item>remove the items whose .strm is gone, which a scan does not always do;</item>
    /// <item>make sure the libraries exist and play through this server;</item>
    /// <item>if new titles have versions, scan the titles alone, then write their versions: in one scan, Jellyfin
    /// can give a renamed title's watch state to one of its versions;</item>
    /// <item>queue a scan if anything changed;</item>
    /// <item>probe again the titles whose stream changed.</item>
    /// </list>
    /// </summary>
    public async Task<SyncReport> RunAsync(IHomeServer home, IEnumerable<Member> members, CancellationToken ct)
    {
        var memberList = members.ToList();
        var report = await WriteAsync(home.OwnTitles(), memberList, ct).ConfigureAwait(false);
        home.RemoveGone();
        var created = await home.EnsureLibrariesAsync(Libraries, ct).ConfigureAwait(false);
        var changed = created || report.Changed;
        if (report.VersionsWithheld > 0)
        {
            await home.ScanAsync(ct).ConfigureAwait(false);
            var versions = await WriteAsync(home.OwnTitles(), memberList, ct).ConfigureAwait(false);
            report = versions with
            {
                Reprobe = report.Reprobe.Concat(versions.Reprobe).Distinct(StringComparer.Ordinal).ToList(),
                VersionsAddedAfterScan = report.VersionsWithheld - versions.VersionsWithheld,
            };
            changed = versions.Changed; // the scan above saw the rest
        }

        if (changed)
        {
            await home.QueueScanAsync(ct).ConfigureAwait(false);
        }

        home.Reprobe(report.Reprobe);
        return report with { LibrariesCreated = created };
    }

    /// <summary>
    /// One write pass, without the Home server: reads the Catalogs and writes the Circle libraries and the Copy
    /// index. Versions of a title whose own .strm is new are withheld (SyncReport.VersionsWithheld).
    /// </summary>
    public async Task<SyncReport> WriteAsync(IEnumerable<Title> ownTitles, IEnumerable<Member> members, CancellationToken ct)
    {
        var memberList = members.ToList();
        var now = _clock();
        var lastState = CircleState.Load(_dataFolder).Members;
        var states = new Dictionary<string, MemberState>(StringComparer.Ordinal);
        var statuses = new Dictionary<string, MemberStatus>(StringComparer.Ordinal);
        var catalogs = new List<MemberCatalog>();
        var capChanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mediaChanged = new HashSet<(string Member, string ItemId)>();

        foreach (var member in memberList)
        {
            var result = await _source.ReadAsync(member, ct).ConfigureAwait(false);
            statuses[member.Name] = result.Status;
            var lastReachable = lastState.GetValueOrDefault(member.Name)?.LastReachable;
            switch (result)
            {
                case CatalogResult.Read read when _cache.Load(member.Name) is { } last
                                                  && IsSharpDrop(last.Entries.Count, read.Entries.Count)
                                                  && lastState.GetValueOrDefault(member.Name)?.HeldDrop is null:
                    // Held for one Sync: applied only if the next Sync sees the drop too.
                    catalogs.Add(last);
                    states[member.Name] = new MemberState(
                        MemberStatus.Reachable,
                        $"Catalog dropped from {last.Entries.Count} to {read.Entries.Count} titles: kept the last one until the next Sync confirms it",
                        last.Entries.Count,
                        last.BitrateCap,
                        now,
                        HeldDrop: read.Entries.Count).WithUnidentified(last.Entries);
                    break;
                case CatalogResult.Read read:
                    states[member.Name] = new MemberState(MemberStatus.Reachable, null, read.Entries.Count, read.BitrateCap, now).WithUnidentified(read.Entries);
                    if (_cache.Load(member.Name) is { } previous)
                    {
                        if (previous.BitrateCap != read.BitrateCap)
                        {
                            capChanged.Add(member.Name);
                        }

                        // The owner replaced a file in place (other tracks, another runtime): same item, other media.
                        var before = previous.Entries.GroupBy(e => e.ItemId).ToDictionary(g => g.Key, g => g.First().Media, StringComparer.Ordinal);
                        foreach (var e in read.Entries)
                        {
                            if (e.Media is not null && before.GetValueOrDefault(e.ItemId) is { } old && old != e.Media)
                            {
                                mediaChanged.Add((member.Name, e.ItemId));
                            }
                        }
                    }

                    var catalog = new MemberCatalog(member.Name, read.Entries, read.BitrateCap);
                    _cache.Save(catalog);
                    catalogs.Add(catalog);
                    break;
                case CatalogResult.Offline offline:
                    var cached = _cache.Load(member.Name);
                    if (cached is not null)
                    {
                        catalogs.Add(cached);
                    }

                    states[member.Name] = new MemberState(MemberStatus.Offline, offline.Reason, cached?.Entries.Count ?? 0, cached?.BitrateCap, lastReachable)
                        .WithUnidentified(cached?.Entries ?? []);
                    break;
                case CatalogResult.Revoked revoked:
                    _cache.Remove(member.Name);
                    states[member.Name] = new MemberState(MemberStatus.Revoked, revoked.Reason, 0, null, lastReachable);
                    break;
            }
        }

        _cache.Prune(memberList.Select(m => m.Name));

        var plan = CirclePlanner.Plan(ownTitles, catalogs);
        var lastIndex = CopyIndex.Load(_dataFolder);
        bool MustReprobe(RemoteTitle t) =>
            t.Copies.Any(c => capChanged.Contains(c.Member) || mediaChanged.Contains((c.Member, c.ItemId)))
            // Played from another file than at the last Sync (a new file at the owner, or another owner): other format.
            || (lastIndex.GetValueOrDefault(t.Key) is { Count: > 0 } last && last[0] != t.Copies[0]);
        var entries = catalogs
            .SelectMany(c => c.Entries.Select(e => (c.Member, Entry: e)))
            .GroupBy(x => (x.Member, x.Entry.ItemId))
            .ToDictionary(g => g.Key, g => g.First().Entry);
        var byName = memberList.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var changes = new Dictionary<LibraryKind, StrmChanges>();
        var reprobe = new List<string>();
        var withheld = 0;
        foreach (var library in Libraries)
        {
            var prefix = FolderOf(library.Kind) + "/";
            var titles = plan.Where(t => t.RelativePath.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            var subtitles = SubtitleTargets(titles, prefix, entries);
            reprobe.AddRange(titles
                .Where(MustReprobe)
                .SelectMany(t => t.Versions.Select(v => v.RelativePath).Prepend(t.RelativePath))
                .Select(p => Path.GetFullPath(Path.Combine(library.Path, p[prefix.Length..]))));
            // The title's own .strm plays the automatic choice; each version's .strm plays one Member's file. Versions of a
            // title whose .strm is new wait for the next pass: scanned together, Jellyfin gives a renamed title's watch
            // state to whichever new item it meets first, often a version (docs/spikes/04-strm-versions.md).
            var strms = titles.ToDictionary(t => t.RelativePath[prefix.Length..], t => _links.Title(t.Key) + "\n");
            foreach (var t in titles)
            {
                if (!File.Exists(Path.Combine(library.Path, t.RelativePath[prefix.Length..])))
                {
                    withheld += t.Versions.Count;
                    continue;
                }

                foreach (var v in t.Versions)
                {
                    strms[v.RelativePath[prefix.Length..]] = _links.Version(t.Key, v) + "\n";
                }
            }

            var applied = StrmFolder.Apply(library.Path, strms, subtitles.Select(s => s.RelativePath));
            var downloaded = await DownloadMissingAsync(library.Path, subtitles, byName, ct).ConfigureAwait(false);
            changes[library.Kind] = applied with { Added = applied.Added + downloaded.Count };
            reprobe.AddRange(downloaded.Select(t => Path.GetFullPath(Path.Combine(library.Path, t.StrmPath))));
        }

        CopyIndex.Write(_dataFolder, plan);
        new CircleState(now, plan.Count, states).Save(_dataFolder);
        return new SyncReport(statuses, plan.Count, changes, reprobe.Distinct(StringComparer.Ordinal).ToList(), withheld);
    }

    /// <summary>
    /// A drop the Sync does not trust at once: more than half of a Catalog of at least 4 titles. A server answering
    /// briefly with a partial Catalog (a rebuilt library, access unticked by mistake) would otherwise empty the
    /// Circle libraries for a whole Sync interval. A Revoked Member still goes at once.
    /// </summary>
    private static bool IsSharpDrop(int before, int after) => before >= 4 && after * 2 < before;

    private sealed record SubtitleTarget(string RelativePath, string StrmPath, Copy Copy, ExternalSubtitle Subtitle);

    /// <summary>
    /// Subtitle files to have next to each .strm: the text subtitles of the title's first Copy (the one normally
    /// played, so the timing matches), named the way Jellyfin recognises: Title.lang[.forced][.sdh].ext.
    /// </summary>
    private static List<SubtitleTarget> SubtitleTargets(
        IEnumerable<RemoteTitle> titles, string prefix, IReadOnlyDictionary<(string Member, string ItemId), CatalogEntry> entries)
    {
        var targets = new List<SubtitleTarget>();
        foreach (var title in titles)
        {
            var copy = title.Copies[0];
            if (!entries.TryGetValue((copy.Member, copy.ItemId), out var entry) || entry.Subtitles is not { Count: > 0 } subs)
            {
                continue;
            }

            var stem = title.RelativePath[prefix.Length..^".strm".Length];
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sub in subs)
            {
                if (SubtitleExtension(sub.Codec) is not { } ext)
                {
                    continue; // image subtitles (PGS, VobSub) can't be fetched as text
                }

                var tags = (sub.Language is { Length: > 0 } lang ? "." + CirclePlanner.Safe(lang) : string.Empty)
                           + (sub.IsForced ? ".forced" : string.Empty)
                           + (sub.IsHearingImpaired ? ".sdh" : string.Empty);
                var name = $"{stem}{tags}.{ext}";
                if (!used.Add(name))
                {
                    name = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{stem}{tags}.{sub.Index}.{ext}");
                    used.Add(name);
                }

                targets.Add(new SubtitleTarget(name, stem + ".strm", copy, sub));
            }
        }

        return targets;
    }

    private static string? SubtitleExtension(string codec) => codec.ToLowerInvariant() switch
    {
        "subrip" or "srt" => "srt",
        "ass" => "ass",
        "ssa" => "ssa",
        "webvtt" or "vtt" => "vtt",
        _ => null,
    };

    /// <summary>Fetches subtitle files not on disk yet; a failed one is retried at the next Sync.</summary>
    private async Task<List<SubtitleTarget>> DownloadMissingAsync(
        string root, IEnumerable<SubtitleTarget> targets, IReadOnlyDictionary<string, Member> members, CancellationToken ct)
    {
        var downloaded = new List<SubtitleTarget>();
        foreach (var target in targets)
        {
            var full = Path.Combine(root, target.RelativePath);
            if (File.Exists(full) || !members.TryGetValue(target.Copy.Member, out var member))
            {
                continue;
            }

            if (await _source.ReadSubtitleAsync(member, target.Copy.ItemId, target.Subtitle, ct).ConfigureAwait(false) is { } text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllTextAsync(full, text, ct).ConfigureAwait(false);
                downloaded.Add(target);
            }
        }

        return downloaded;
    }

    private static string FolderOf(LibraryKind kind) => kind == LibraryKind.Movies ? CirclePlanner.MoviesFolder : CirclePlanner.ShowsFolder;
}
