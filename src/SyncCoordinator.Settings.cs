using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;

namespace XivSyncManager;

public sealed partial class SyncCoordinator
{
    public void SetKeepFallbackUntilReentry(bool enabled)
    {
        pendingReapplications.Clear();
        configuration.KeepFallbackUntilReentry = enabled;
        duplicatePolicy.ResetSelections();
        configuration.Save();
        RefreshSoon();
    }

    public void SetStaleIndexRetention(IndexRetention retention)
    {
        if (!Enum.IsDefined(retention)) return;
        configuration.StaleIndexRetention = retention;
        Plugin.Log.Info("[Configuration] Stale index retention changed to {Retention}.", retention);
        nextIndexExpiryCheck = DateTime.MinValue;
        configuration.Save();
        RefreshSoon();
    }

    public void SetAutomaticManagement(bool enabled)
    {
        pendingReapplications.Clear();
        Plugin.Log.Info("[Management] Automatic management {State}.", enabled ? "enabled" : "disabled");
        configuration.AutomaticManagement = enabled;
        // An explicit choice ends first-run setup, even if it matches the default.
        configuration.SetupVersion = FirstRunSetup.CurrentVersion;
        duplicatePolicy.ResetSelections();
        configuration.Save();
        RefreshSoon();
    }

    // Panic button: turn XSM off and hand every pause it made or was asked to make back to the syncs.
    public void PanicRestoreAll()
    {
        pendingReapplications.Clear();
        Plugin.Log.Warning("[Management] Panic restore: management off, releasing {Count} owned pauses.", configuration.OwnedPauses.Count);
        configuration.AutomaticManagement = false;
        configuration.SetupVersion = FirstRunSetup.CurrentVersion;
        configuration.ManualPauses.Clear();
        configuration.CharacterPauses.Clear();
        configuration.AutomaticExceptions.Clear();
        foreach (var owned in configuration.OwnedPauses.Values) owned.RestoreRequested = true;
        duplicatePolicy.ResetSelections();
        configuration.Save();
        RefreshSoon();
    }

    public HoldState HoldStateFor(PairSnapshot pair)
    {
        lock (SyncRoot) return SimpleStatusReport.HoldFor(pair, configuration.OwnedPauses.GetValueOrDefault(pair.Key));
    }

    public SimpleStatus SimpleStatus(IReadOnlyList<SelfTestCheck>? selfTest = null)
    {
        lock (SyncRoot)
        {
            var health = Health();
            var slipped = Pairs.Count(p => SimpleStatusReport.HoldFor(p, configuration.OwnedPauses.GetValueOrDefault(p.Key)) == HoldState.Slipped);
            return SimpleStatusReport.Build(configuration.AutomaticManagement, health, slipped, UnstableRoutes,
                selfTest?.Count(c => c.Result == SelfTestResult.Fail) ?? 0,
                Providers.Where(p => !p.Integrations.Pending && p.Integrations.RequiredProblems > 0).Select(p => p.Provider).ToArray());
        }
    }

    public void SetViewLevel(ViewLevel level)
    {
        if (!System.Enum.IsDefined(level) || configuration.ViewLevel == level) return;
        configuration.ViewLevel = level;
        configuration.Save();
    }

    public void SetControlMode(SyncControlMode mode)
    {
        if (configuration.ControlMode == mode) return;
        pendingReapplications.Clear();
        configuration.ControlMode = mode;
        Plugin.Log.Info("[Management] Control mode set to {Mode}.", mode);
        if (mode == SyncControlMode.Orchestrator)
        {
            // Orchestrator does not step back for plugin-side edits; hand suspended pairs back.
            foreach (var key in configuration.AutomaticExceptions) { errors.Remove(key); ClearRetryState(key); }
            configuration.AutomaticExceptions.Clear();
        }
        duplicatePolicy.ResetSelections();
        configuration.Save();
        RefreshSoon();
    }

    public void SetManualPause(PairSnapshot pair, bool paused)
    {
        pendingReapplications.Clear();
        if (pair.CharacterIdentity != null) duplicatePolicy.ForgetSelection(pair.CharacterIdentity);
        if (paused) configuration.ManualPauses.Add(pair.Key);
        else
        {
            configuration.ManualPauses.Remove(pair.Key);
            if (configuration.OwnedPauses.TryGetValue(pair.Key, out var owned)) owned.RestoreRequested = true;
            if (pair.CharacterIdentity != null) configuration.PreferredProviders[pair.CharacterIdentity] = pair.Provider;
        }
        ClearRetryState(pair.Key);
        configuration.Save();
        RefreshSoon();
    }

    internal static string AccountIdentity(PairSnapshot pair) => "account:" + pair.Key;

    private IEnumerable<string> CharacterRouteKeys(DuplicateCharacter character) =>
        (configuration.DuplicateCharacters.GetValueOrDefault(character.Identity)?.Routes.Keys.AsEnumerable() ?? [])
            .Concat(character.Pairs.Select(p => p.Key)).Distinct(StringComparer.Ordinal);

    public bool IsCharacterPaused(DuplicateCharacter character) => configuration.CharacterPauses.Contains(character.Identity)
        || character.Pairs.Any(p => configuration.ManualPauses.Contains(p.Key))
        || CharacterRouteKeys(character).Any(configuration.ManualPauses.Contains);

    public bool CanResumeCharacter(DuplicateCharacter character)
    {
        if (IsCharacterPaused(character)) return true;
        if (configuration.AutomaticManagement) return false;
        foreach (var pair in character.Pairs)
            if (IsRetained(pair.Key)) return true;
        foreach (var key in CharacterRouteKeys(character))
            if (IsRetained(key)) return true;
        return false;

        bool IsRetained(string key) => configuration.OwnedPauses.TryGetValue(key, out var owned)
            && !owned.RestoreRequested;
    }

    public void SetCharacterPaused(DuplicateCharacter character, bool paused)
    {
        pendingReapplications.Clear();
        Plugin.Log.Info("[Management] Character {Action} requested across {ProviderCount} identified sync plugins.",
            paused ? "pause" : "resume", character.Providers.Count);
        duplicatePolicy.ForgetSelection(character.Identity);
        var accountOnly = character.Pairs.Count > 0 && character.Pairs.All(p => p.CharacterIdentity == null);
        if (paused && !accountOnly) configuration.CharacterPauses.Add(character.Identity);
        else configuration.CharacterPauses.Remove(character.Identity);
        var keys = CharacterRouteKeys(character)
            .Concat(configuration.OwnedPauses.Where(entry => entry.Value.CharacterIdentity == character.Identity).Select(entry => entry.Key))
            .Distinct().ToArray();
        foreach (var key in keys)
        {
            // Migrate old individual choices to the character choice and retry explicitly requested changes.
            if (accountOnly && paused) configuration.ManualPauses.Add(key);
            else configuration.ManualPauses.Remove(key);
            if (paused) configuration.AutomaticExceptions.Remove(key);
            else if (configuration.OwnedPauses.TryGetValue(key, out var owned)) owned.RestoreRequested = true;
            ClearRetryState(key);
        }
        configuration.Save();
        RefreshSoon();
    }

    public void SetPreferred(string identity, SyncProvider? provider)
    {
        pendingReapplications.Clear();
        duplicatePolicy.ForgetSelection(identity);
        if (provider == null) configuration.PreferredProviders.Remove(identity);
        else configuration.PreferredProviders[identity] = provider.Value;
        configuration.Save();
        RefreshSoon();
    }

    public void UseAutomaticRules(PairSnapshot pair)
    {
        configuration.AutomaticExceptions.Remove(pair.Key);
        ClearRetryState(pair.Key);
        configuration.Save();
        RefreshSoon();
    }

    public void ClearCache()
    {
        lock (SyncRoot)
        {
            // Keep restoration records and running requests until the sync confirms release.
            // Service priority and preferred sync choices are preferences, not cached observations.
            foreach (var owned in configuration.OwnedPauses.Values) owned.RestoreRequested = true;
            configuration.ObservedCharacters.Clear();
            configuration.DuplicateCharacters.Clear();
            configuration.CharacterIndexActivity.Clear();
            onlineIndexedCharacters.Clear();
            indexedIdentities = null;
            sections.Clear();
            indexActivityDirty = false;
            indexSaveDue = false;
            configuration.ManualPauses.Clear();
            configuration.CharacterPauses.Clear();
            configuration.AutomaticExceptions.Clear();
            errors.Clear();
            retryFailures.Clear();
            retryDirections.Clear();
            stalledOperations.Clear();
            pendingReapplications.Clear();
            profileErrors.Clear();
            queuedMedia.Clear();
            mediaErrors.Clear();
            audioHistory.Clear();
            connectionErrors.Clear();
            retryAfter.Clear();
            automaticPauses.Clear();
            duplicatePolicy.ResetSelections();
            configuration.Save();
            RefreshSoon();
        }
    }

    // Hover text for the priority arrows and preference menu. Cached until the next engine pass.
    public string PreviewPriorityMove(int index, int offset)
    {
        lock (SyncRoot)
        {
            var target = index + offset;
            if (!configuration.AutomaticManagement || target < 0 || target >= configuration.Priority.Count) return "";
            return Preview($"priority:{index}:{offset}", c =>
                (c.Priority[index], c.Priority[target]) = (c.Priority[target], c.Priority[index]), p => p.ResetSelections());
        }
    }

    public string PreviewPreferred(string identity, SyncProvider? provider)
    {
        lock (SyncRoot)
        {
            if (!configuration.AutomaticManagement) return "";
            return Preview($"preferred:{identity}:{provider}", c =>
            {
                if (provider == null) c.PreferredProviders.Remove(identity);
                else c.PreferredProviders[identity] = provider.Value;
            }, p => p.ForgetSelection(identity));
        }
    }

    private string Preview(string cacheKey, Action<Configuration> change, Action<DuplicatePolicy> reset)
    {
        if (previewCache.TryGetValue(cacheKey, out var cached)) return cached;
        var changes = DecisionPreview.Preview(duplicatePolicy, Stopwatch.GetTimestamp(), lastRouted, configuration,
            Providers, lastVisible, change, reset);
        var names = Characters.ToDictionary(c => c.Identity, c => c.DisplayName, StringComparer.Ordinal);
        return previewCache[cacheKey] = DecisionPreview.Summarize(changes, id => names.GetValueOrDefault(id, id));
    }

    public void MovePriority(int index, int offset)
    {
        var target = index + offset;
        if (target < 0 || target >= configuration.Priority.Count) return;
        pendingReapplications.Clear();
        (configuration.Priority[index], configuration.Priority[target]) = (configuration.Priority[target], configuration.Priority[index]);
        duplicatePolicy.ResetSelections();
        configuration.Save();
        RefreshSoon();
    }
}
