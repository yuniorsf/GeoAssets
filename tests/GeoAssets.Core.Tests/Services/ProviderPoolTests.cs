using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Core.Tests;
using Xunit;

namespace GeoAssets.Core.Tests.Services;

public class ProviderPoolTests
{
    private static TestAssetProvider Provider() => new();

    // ── All ───────────────────────────────────────────────────────────────────

    [Fact]
    public void All_NewInstance_ReturnsEmptyList()
    {
        new ProviderPool().All.Should().BeEmpty();
    }

    [Fact]
    public void All_AfterAdd_ContainsAddedEntry()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        sut.All.Should().ContainSingle().Which.Should().BeSameAs(entry);
    }

    // ── Active ────────────────────────────────────────────────────────────────

    [Fact]
    public void Active_NoActiveEntry_ThrowsInvalidOperationException()
    {
        var sut = new ProviderPool();
        sut.Add("A", Provider());
        var act = () => sut.Active;
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Active_AfterSetActive_ReturnsActiveEntry()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        sut.SetActive(entry.Id);
        sut.Active.Should().BeSameAs(entry);
    }

    // ── Add ───────────────────────────────────────────────────────────────────

    [Fact]
    public void Add_ReturnsEntryWithCorrectName()
    {
        new ProviderPool().Add("MyLayer", Provider()).Name.Should().Be("MyLayer");
    }

    [Fact]
    public void Add_ReturnedEntry_IsOpenAndEnabled()
    {
        var entry = new ProviderPool().Add("A", Provider());
        entry.IsOpen.Should().BeTrue();
        entry.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public void Add_ReturnedEntry_IsNotActive()
    {
        new ProviderPool().Add("A", Provider()).IsActive.Should().BeFalse();
    }

    [Fact]
    public void Add_NoPluginArgs_DefaultsToEmptyPluginIdAndValues()
    {
        var entry = new ProviderPool().Add("A", Provider());
        entry.PluginId.Should().BeEmpty();
        entry.Values.Should().BeEmpty();
    }

    [Fact]
    public void Add_WithPluginIdAndValues_PopulatesThem()
    {
        // XD01-157: ProviderEntry must retain the reconnect config it was created from so it can
        // round-trip into ProjectProviderEntry later — fails without the fix (fields don't exist).
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["url"] = "https://example.test" };
        var entry = new ProviderPool().Add("A", Provider(), "rest", values);

        entry.PluginId.Should().Be("rest");
        entry.Values.Should().BeEquivalentTo(values);
    }

    [Fact]
    public void Add_WithValues_StoresAnIndependentCopy()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["url"] = "https://example.test" };
        var entry = new ProviderPool().Add("A", Provider(), "rest", values);

        values["url"] = "mutated";

        entry.Values["url"].Should().Be("https://example.test");
    }

    [Fact]
    public void Add_FiresChanged()
    {
        var sut = new ProviderPool();
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Add("A", Provider());
        fired.Should().BeTrue();
    }

    [Fact]
    public void Add_FiresEntryAddedWithTheNewEntry()
    {
        // XD01-83: EntryAdded is the pool-level replacement for the @ref-based boot-flow
        // coupling — fails without the fix (event doesn't exist / never fires).
        var sut = new ProviderPool();
        ProviderEntry? received = null;
        sut.EntryAdded += (_, entry) => received = entry;

        var added = sut.Add("A", Provider());

        received.Should().BeSameAs(added);
    }

    [Fact]
    public void Add_DoesNotFireEntryAddedOnUnrelatedMutations()
    {
        // EntryAdded must stay distinct from Changed — SetActive/Enable/etc. must not
        // double-fire the map render this event is meant to drive.
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        var entryAddedCount = 0;
        sut.EntryAdded += (_, _) => entryAddedCount++;

        sut.SetActive(entry.Id);
        sut.Rename(entry.Id, "B");
        sut.Disable(entry.Id);

        entryAddedCount.Should().Be(0);
    }

    // ── RestoreEntry ──────────────────────────────────────────────────────────

    [Fact]
    public void RestoreEntry_ReturnsEntryWithRestoredState()
    {
        var sut = new ProviderPool();
        var entry = sut.RestoreEntry("A", Provider(), position: 2, isOpen: false, isEnabled: false, isActive: false);

        entry.Name.Should().Be("A");
        entry.Position.Should().Be(2);
        entry.IsOpen.Should().BeFalse();
        entry.IsEnabled.Should().BeFalse();
        entry.IsActive.Should().BeFalse();
    }

    [Fact]
    public void RestoreEntry_WithPluginIdAndValues_PopulatesThem()
    {
        // XD01-157: reconnect config must survive a restore, same as a fresh Add.
        var sut = new ProviderPool();
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["url"] = "https://example.test" };

        var entry = sut.RestoreEntry("A", Provider(), 0, true, true, false, "rest", values);

        entry.PluginId.Should().Be("rest");
        entry.Values.Should().BeEquivalentTo(values);
    }

    [Fact]
    public void RestoreEntry_NoPluginArgs_DefaultsToEmptyPluginIdAndValues()
    {
        var sut = new ProviderPool();
        var entry = sut.RestoreEntry("A", Provider(), 0, true, true, false);

        entry.PluginId.Should().BeEmpty();
        entry.Values.Should().BeEmpty();
    }

    [Fact]
    public void RestoreEntry_AddsToAll()
    {
        var sut = new ProviderPool();
        var entry = sut.RestoreEntry("A", Provider(), 0, true, true, false);
        sut.All.Should().ContainSingle().Which.Should().BeSameAs(entry);
    }

    [Fact]
    public void RestoreEntry_IsActiveTrue_OtherEntriesBecomeInactive()
    {
        var sut = new ProviderPool();
        var a = sut.Add("A", Provider());
        sut.SetActive(a.Id);

        var restored = sut.RestoreEntry("B", Provider(), 0, true, true, true);

        a.IsActive.Should().BeFalse();
        restored.IsActive.Should().BeTrue();
    }

    [Fact]
    public void RestoreEntry_FiresChangedExactlyOnce()
    {
        var sut = new ProviderPool();
        var count = 0;
        sut.Changed += (_, _) => count++;
        sut.RestoreEntry("A", Provider(), 0, true, true, true);
        count.Should().Be(1);
    }

    [Fact]
    public void RestoreEntry_FiresEntryAddedWithTheRestoredEntry()
    {
        // The map renderer subscribes to EntryAdded to render a provider's features; a
        // restored entry needs the same treatment as one added via Add.
        var sut = new ProviderPool();
        ProviderEntry? received = null;
        sut.EntryAdded += (_, entry) => received = entry;

        var restored = sut.RestoreEntry("A", Provider(), 0, true, true, false);

        received.Should().BeSameAs(restored);
    }

    // ── SetActive ─────────────────────────────────────────────────────────────

    [Fact]
    public void SetActive_ExistingId_SetsEntryActive()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        sut.SetActive(entry.Id);
        entry.IsActive.Should().BeTrue();
    }

    [Fact]
    public void SetActive_ExistingId_OpensAndEnablesEntry()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        entry.IsOpen = false;
        entry.IsEnabled = false;
        sut.SetActive(entry.Id);
        entry.IsOpen.Should().BeTrue();
        entry.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public void SetActive_ExistingId_OtherEntriesBecomeInactive()
    {
        var sut = new ProviderPool();
        var a = sut.Add("A", Provider());
        var b = sut.Add("B", Provider());
        sut.SetActive(a.Id);
        sut.SetActive(b.Id);
        a.IsActive.Should().BeFalse();
        b.IsActive.Should().BeTrue();
    }

    [Fact]
    public void SetActive_ExistingId_FiresChanged()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        var count = 0;
        sut.Changed += (_, _) => count++;
        sut.SetActive(entry.Id);
        count.Should().Be(1);
    }

    [Fact]
    public void SetActive_UnknownId_DoesNotFireChanged()
    {
        var sut = new ProviderPool();
        sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.SetActive(Guid.NewGuid());
        fired.Should().BeFalse();
    }

    [Fact]
    public void SetActive_UnknownId_AllEntriesBecomeInactive()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        sut.SetActive(entry.Id);
        sut.SetActive(Guid.NewGuid());
        entry.IsActive.Should().BeFalse();
    }

    // ── Open ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Open_ExistingId_SetsIsOpenTrue()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        entry.IsOpen = false;
        sut.Open(entry.Id);
        entry.IsOpen.Should().BeTrue();
    }

    [Fact]
    public void Open_ExistingId_FiresChanged()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Open(entry.Id);
        fired.Should().BeTrue();
    }

    [Fact]
    public void Open_UnknownId_DoesNotFireChanged()
    {
        var sut = new ProviderPool();
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Open(Guid.NewGuid());
        fired.Should().BeFalse();
    }

    // ── Close ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Close_ExistingId_SetsIsOpenFalse()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        sut.Close(entry.Id);
        entry.IsOpen.Should().BeFalse();
    }

    [Fact]
    public void Close_ExistingId_FiresChanged()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Close(entry.Id);
        fired.Should().BeTrue();
    }

    [Fact]
    public void Close_UnknownId_DoesNotFireChanged()
    {
        var sut = new ProviderPool();
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Close(Guid.NewGuid());
        fired.Should().BeFalse();
    }

    // ── Enable ────────────────────────────────────────────────────────────────

    [Fact]
    public void Enable_ExistingId_SetsIsEnabledTrue()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        entry.IsEnabled = false;
        sut.Enable(entry.Id);
        entry.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public void Enable_ExistingId_FiresChanged()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Enable(entry.Id);
        fired.Should().BeTrue();
    }

    [Fact]
    public void Enable_UnknownId_DoesNotFireChanged()
    {
        var sut = new ProviderPool();
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Enable(Guid.NewGuid());
        fired.Should().BeFalse();
    }

    // ── Disable ───────────────────────────────────────────────────────────────

    [Fact]
    public void Disable_ExistingId_SetsIsEnabledFalse()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        sut.Disable(entry.Id);
        entry.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public void Disable_ExistingId_FiresChanged()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Disable(entry.Id);
        fired.Should().BeTrue();
    }

    [Fact]
    public void Disable_UnknownId_DoesNotFireChanged()
    {
        var sut = new ProviderPool();
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Disable(Guid.NewGuid());
        fired.Should().BeFalse();
    }

    // ── OpenAll ───────────────────────────────────────────────────────────────

    [Fact]
    public void OpenAll_SetsIsOpenTrueOnEveryEntry()
    {
        var sut = new ProviderPool();
        var a = sut.Add("A", Provider());
        var b = sut.Add("B", Provider());
        a.IsOpen = false;
        b.IsOpen = false;

        sut.OpenAll();

        a.IsOpen.Should().BeTrue();
        b.IsOpen.Should().BeTrue();
    }

    [Fact]
    public void OpenAll_FiresChanged()
    {
        var sut = new ProviderPool();
        sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.OpenAll();
        fired.Should().BeTrue();
    }

    // ── CloseAll ──────────────────────────────────────────────────────────────

    [Fact]
    public void CloseAll_SetsIsOpenFalseOnEveryEntry()
    {
        var sut = new ProviderPool();
        var a = sut.Add("A", Provider());
        var b = sut.Add("B", Provider());

        sut.CloseAll();

        a.IsOpen.Should().BeFalse();
        b.IsOpen.Should().BeFalse();
    }

    [Fact]
    public void CloseAll_FiresChanged()
    {
        var sut = new ProviderPool();
        sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.CloseAll();
        fired.Should().BeTrue();
    }

    // ── EnableAll ─────────────────────────────────────────────────────────────

    [Fact]
    public void EnableAll_SetsIsEnabledTrueOnEveryEntry()
    {
        var sut = new ProviderPool();
        var a = sut.Add("A", Provider());
        var b = sut.Add("B", Provider());
        a.IsEnabled = false;
        b.IsEnabled = false;

        sut.EnableAll();

        a.IsEnabled.Should().BeTrue();
        b.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public void EnableAll_FiresChanged()
    {
        var sut = new ProviderPool();
        sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.EnableAll();
        fired.Should().BeTrue();
    }

    // ── DisableAll ────────────────────────────────────────────────────────────

    [Fact]
    public void DisableAll_SetsIsEnabledFalseOnEveryEntry()
    {
        var sut = new ProviderPool();
        var a = sut.Add("A", Provider());
        var b = sut.Add("B", Provider());

        sut.DisableAll();

        a.IsEnabled.Should().BeFalse();
        b.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public void DisableAll_FiresChanged()
    {
        var sut = new ProviderPool();
        sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.DisableAll();
        fired.Should().BeTrue();
    }

    // ── Rename ────────────────────────────────────────────────────────────────

    [Fact]
    public void Rename_ExistingId_UpdatesName()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("Old", Provider());
        sut.Rename(entry.Id, "New");
        entry.Name.Should().Be("New");
    }

    [Fact]
    public void Rename_ExistingId_FiresChanged()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Rename(entry.Id, "B");
        fired.Should().BeTrue();
    }

    [Fact]
    public void Rename_UnknownId_DoesNotFireChanged()
    {
        var sut = new ProviderPool();
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Rename(Guid.NewGuid(), "X");
        fired.Should().BeFalse();
    }

    // ── Remove ────────────────────────────────────────────────────────────────

    [Fact]
    public void Remove_NonActiveEntry_RemovesFromAll()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        sut.Remove(entry.Id);
        sut.All.Should().BeEmpty();
    }

    [Fact]
    public void Remove_NonActiveEntry_FiresChanged()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Remove(entry.Id);
        fired.Should().BeTrue();
    }

    [Fact]
    public void Remove_ActiveEntry_DoesNotRemove()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        sut.SetActive(entry.Id);
        sut.Remove(entry.Id);
        sut.All.Should().ContainSingle();
    }

    [Fact]
    public void Remove_ActiveEntry_DoesNotFireChanged()
    {
        var sut = new ProviderPool();
        var entry = sut.Add("A", Provider());
        sut.SetActive(entry.Id);
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Remove(entry.Id);
        fired.Should().BeFalse();
    }

    [Fact]
    public void Remove_UnknownId_DoesNotFireChanged()
    {
        var sut = new ProviderPool();
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.Remove(Guid.NewGuid());
        fired.Should().BeFalse();
    }

    // ── ClearAll ──────────────────────────────────────────────────────────────

    [Fact]
    public void ClearAll_RemovesEveryEntry_IncludingTheActiveOne()
    {
        // The point of ClearAll over Remove: Remove refuses to remove the active entry, which
        // would make a full-pool reset impossible whenever something is active (always true
        // once any entry has been added).
        var sut = new ProviderPool();
        var a = sut.Add("A", Provider());
        sut.Add("B", Provider());
        sut.SetActive(a.Id);

        sut.ClearAll();

        sut.All.Should().BeEmpty();
    }

    [Fact]
    public void ClearAll_FiresChanged()
    {
        var sut = new ProviderPool();
        sut.Add("A", Provider());
        var fired = false;
        sut.Changed += (_, _) => fired = true;
        sut.ClearAll();
        fired.Should().BeTrue();
    }

    [Fact]
    public void ClearAll_EmptyPool_FiresChangedWithoutThrowing()
    {
        var sut = new ProviderPool();
        var act = sut.ClearAll;
        act.Should().NotThrow();
    }

    [Fact]
    public void ClearAll_FiresEntryRemovedForEveryEntry_AfterTheyAreGone()
    {
        // A WMS tile layer is keyed by its entry's id: a Project open/discard empties the pool and
        // reconnects as new entries, so the map has to hear which ids went or their layers stay drawn.
        var sut = new ProviderPool();
        var a = sut.Add("A", Provider());
        var b = sut.Add("B", Provider());
        sut.SetActive(a.Id);
        var removed = new List<ProviderEntry>();
        var poolSizes = new List<int>();
        sut.EntryRemoved += (_, entry) => { removed.Add(entry); poolSizes.Add(sut.All.Count); };

        sut.ClearAll();

        removed.Should().Equal(a, b);
        poolSizes.Should().OnlyContain(count => count == 0);
    }

    [Fact]
    public void Remove_FiresEntryRemovedWithTheRemovedEntry()
    {
        var sut = new ProviderPool();
        sut.Add("A", Provider());
        var b = sut.Add("B", Provider());
        ProviderEntry? received = null;
        sut.EntryRemoved += (_, entry) => received = entry;

        sut.Remove(b.Id);

        received.Should().BeSameAs(b);
    }

    [Fact]
    public void Remove_ActiveOrUnknownEntry_DoesNotFireEntryRemoved()
    {
        var sut = new ProviderPool();
        var a = sut.Add("A", Provider());
        sut.SetActive(a.Id);
        var fired = 0;
        sut.EntryRemoved += (_, _) => fired++;

        sut.Remove(a.Id);
        sut.Remove(Guid.NewGuid());

        fired.Should().Be(0);
    }

    // ── ToPersistedEntries ────────────────────────────────────────────────────

    [Fact]
    public void ToPersistedEntries_EmptyPool_ReturnsEmptyList()
    {
        new ProviderPool().ToPersistedEntries().Should().BeEmpty();
    }

    [Fact]
    public void ToPersistedEntries_MapsEveryFieldFromTheLiveEntry()
    {
        // XD01-157: this is the round-trip counterpart to RestoreEntry — fails without it (no
        // way to turn live pool state back into the persisted ProjectProviderEntry shape).
        var sut = new ProviderPool();
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["url"] = "https://example.test" };
        var entry = sut.RestoreEntry("A", Provider(), 0, isOpen: true, isEnabled: false, isActive: true, "rest", values);

        var persisted = sut.ToPersistedEntries().Should().ContainSingle().Subject;

        persisted.Name.Should().Be(entry.Name);
        persisted.PluginId.Should().Be("rest");
        persisted.Values.Should().BeEquivalentTo(values);
        persisted.IsOpen.Should().BeTrue();
        persisted.IsEnabled.Should().BeFalse();
        persisted.IsActive.Should().BeTrue();
    }

    [Fact]
    public void ToPersistedEntries_PositionsEntriesByPoolOrder()
    {
        var sut = new ProviderPool();
        sut.Add("A", Provider());
        sut.Add("B", Provider());
        sut.Add("C", Provider());

        var persisted = sut.ToPersistedEntries();

        persisted.Select(p => (p.Name, p.Position)).Should().Equal(
            ("A", 0), ("B", 1), ("C", 2));
    }

    [Fact]
    public void ToPersistedEntries_ReturnsValuesAsAnIndependentCopy()
    {
        // Mutating the live entry's Values afterward must not reach back into an already-taken
        // snapshot — SaveAsync holds onto the snapshot across an await.
        var sut = new ProviderPool();
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["url"] = "https://example.test" };
        var entry = sut.Add("A", Provider(), "rest", values);

        var persisted = sut.ToPersistedEntries().Single();
        entry.Values["url"] = "mutated";

        persisted.Values["url"].Should().Be("https://example.test");
    }
}
