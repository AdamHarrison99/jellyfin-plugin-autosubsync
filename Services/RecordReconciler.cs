using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.AutoSubSync.Data;
using Jellyfin.Plugin.AutoSubSync.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AutoSubSync.Services;

// Holds the record store to what discovery still offers. The status panel counts what survives.
public class RecordReconciler
{
    private readonly ISyncStore _store;
    private readonly BackupVault _vault;
    private readonly ILogger<RecordReconciler> _logger;

    public RecordReconciler(ISyncStore store, BackupVault vault, ILogger<RecordReconciler> logger)
    {
        _store = store;
        _vault = vault;
        _logger = logger;
    }

    // Settles one item against the targets discovery just offered for it.
    public void Reconcile(Guid itemId, IReadOnlyList<SubtitleTarget> targets)
    {
        var keys = new HashSet<string>(targets.Select(t => t.Key), StringComparer.Ordinal);

        // ! Deduplication renames a survivor and leaves its key behind. The path still matches.
        var paths = new HashSet<string>(
            targets.Where(t => t.SubtitlePath is not null).Select(t => t.SubtitlePath!),
            StringComparer.OrdinalIgnoreCase);

        var drop = new List<Guid>();

        foreach (var record in _store.GetByItemId(itemId))
        {
            // ! A row that ended Synced cannot also have failed. Only a stage the successful
            //   run never revisits survives, and nothing else takes it off the table.
            if (DropSupersededStages(record))
            {
                _store.Upsert(record);
            }

            var offered = keys.Contains(record.TargetKey)
                || (record.OutputPath is not null && paths.Contains(record.OutputPath))
                || Downloaded(record);

            // ! Never restamped Stale. Reopened by the removed file itself, not by its target key.
            if (record.Retired)
            {
                // ! The file itself, not the offer. Stale item metadata still names a removed one.
                if (record.OutputPath is null
                    || !paths.Contains(record.OutputPath)
                    || !File.Exists(record.OutputPath))
                {
                    continue;
                }

                record.Retired = false;
                record.Stale = false;
                _store.Upsert(record);
                continue;
            }

            if (offered == !record.Stale)
            {
                continue;
            }

            if (offered)
            {
                record.Stale = false;
                _store.Upsert(record);
                continue;
            }

            // ! Nothing to restore is the only licence to delete. A BackupPath row is the sole
            //   pointer to its vault copy.
            if (record.BackupPath is null && record.OutputPath is null)
            {
                drop.Add(record.Id);
                continue;
            }

            record.Stale = true;
            _store.Upsert(record);
        }

        Drop(drop);
    }

    // True when a stage was dropped. The row's own outcome is what the table must agree with.
    private static bool DropSupersededStages(SyncRecord record)
        => record.Status == SyncStatus.Synced
           && record.Stages.RemoveAll(stage => stage.Outcome == StageOutcome.Failed) > 0;

    // ! A download stops being offered the moment its own file fills the language it bought.
    //   The row names a subtitle that is in the library, so the offer cannot decide it.
    private static bool Downloaded(SyncRecord record)
        => record.Origin == SubtitleOrigin.Acquired
           && record.OutputPath is { } path
           && File.Exists(path);

    // Records for items outside the enabled libraries.
    public void MarkOutOfScope(IEnumerable<Guid> inScope, bool anyLibraryEnabled)
    {
        var seen = new HashSet<Guid>(inScope);

        // ! Enabled but empty has measured nothing: an unmounted share, or a library still
        //   loading. Only a scope the settings emptied may mark every row.
        if (seen.Count == 0 && anyLibraryEnabled)
        {
            return;
        }

        var stranded = _store.GetAll()
            .Where(r => !r.Stale && !r.Retired && !seen.Contains(r.ItemId))
            .ToList();

        if (stranded.Count == 0)
        {
            return;
        }

        foreach (var record in stranded)
        {
            record.Stale = true;
        }

        _store.UpsertMany(stranded);
        _logger.LogInformation(
            "Marked {Count} records stale for items outside the enabled libraries",
            stranded.Count);
    }

    private void Drop(List<Guid> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        foreach (var id in ids)
        {
            _vault.Discard(id);
        }

        _store.RemoveMany(ids);
        _logger.LogInformation("Dropped {Count} records for subtitles that are gone", ids.Count);
    }
}
