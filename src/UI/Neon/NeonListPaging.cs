using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SpirePatch;

internal sealed partial class NeonWorkbenchView
{
    public int ModPageSizeLimit { get; private set; }
    public IReadOnlyList<int> AllowedModPageSizeLimits => NeonWorkbenchPreferencesStore.AllowedModPageSizeLimits;
    public event Action<int>? ModPageSizeLimitChanged;

    public void SetModPageSizeLimit(int limit, bool notifyHost = true)
    {
        limit = NeonWorkbenchPreferencesStore.NormalizeModPageSizeLimit(limit);
        if (limit == ModPageSizeLimit) return;

        int selectedIndex = -1;
        if (selectedModId != null && currentSnapshot?.HasInventory == true)
        {
            var rows = NeonWorkbenchBuilder.FilterAndSort(currentSnapshot.AllRows, activeFilter, searchBox.Text, sortBy);
            selectedIndex = Array.FindIndex(rows, row => row.Mod.Id.Equals(selectedModId, StringComparison.OrdinalIgnoreCase));
        }
        ModPageSizeLimit = limit;
        modPageSizeCombo.SelectedItem = $"{limit}/页";
        ChangeNeonModPage(selectedIndex < 0 ? neonModPage : selectedIndex / limit + 1);
        if (selectedIndex >= 0 && workbenchMode == "list") ScrollModRowIntoView(selectedModId!);
        if (notifyHost) ModPageSizeLimitChanged?.Invoke(limit);
    }

    internal const int NeonInitialModRows = 20;
    const int NeonRevealBatchSize = 10;
    const double NeonRevealDistance = 180;
    NeonWorkbenchRow[] neonFullPage = [];
    NeonWorkbenchRow[] neonFilteredRows = [];
    int neonRevealedCount;
    bool neonRevealQueued;
    TextBlock? neonRevealHint;
    int neonModPage = 1;
    int neonListScrollRequest;
    long neonRowBuildCount;
    bool neonExplicitPage;
    readonly Dictionary<string, PageRow> neonPageRows = new(StringComparer.OrdinalIgnoreCase);
    Border? neonPagePager;
    TextBlock? neonPageLabel;
    Button? neonPageFirst, neonPagePrevious, neonPageNext, neonPageLast;
    int neonCurrentTotalPages = 1;
    internal Action<string, string>? DebugRowLifecycleEvent;
    sealed record PageRow(NeonWorkbenchRow Row, Border Element, bool Running,
        bool Highlighted, NeonInlineToggleStatus? InlineStatus, bool IsAltRow);

    internal int NeonRealizedModRows => neonPageRows.Count;
    internal long NeonModRowBuildCount => neonRowBuildCount;
    internal int NeonCurrentModPage => neonModPage;
    internal void SetNeonPerfNameSort() => sortCombo.SelectedIndex = 0;
    internal void SetNeonPrioritySort() => sortCombo.SelectedIndex = 1;

    void ResetNeonListChildren()
    {
        ClearVisualSortHold();
        deskContentStack.Children.Clear();
        visibleRowVisuals.Clear();
        neonPageRows.Clear();
        neonFullPage = [];
        neonFilteredRows = [];
        neonRevealedCount = 0;
        neonTopPagerHost.Visibility = Visibility.Collapsed;
    }

    // Only visible inputs participate: inspector data is always obtained from the latest snapshot.
    // A reused row's event closures still refer to visual.CurrentRow (updated in place when manifest moves).
    static bool SameMod(ManagedMod a, ManagedMod b) =>
        (a with { Dependencies = b.Dependencies }) == b &&
        a.Dependencies.SequenceEqual(b.Dependencies);

    static bool SameEdge(ModDependencyEdge? a, ModDependencyEdge? b)
    {
        if (a == null || b == null) return a == b;
        return SameMod(a.Dependent, b.Dependent) &&
            (a.Prerequisite == null || b.Prerequisite == null
                ? a.Prerequisite == b.Prerequisite : SameMod(a.Prerequisite, b.Prerequisite)) &&
            (a with { Dependent = b.Dependent, Prerequisite = b.Prerequisite }) == b;
    }

    static bool SameVisualRow(NeonWorkbenchRow a, NeonWorkbenchRow b) =>
        SameMod(a.Mod, b.Mod) && a.Category == b.Category &&
        a.SourceMuted == b.SourceMuted && a.HasDanger == b.HasDanger && a.HasWarn == b.HasWarn &&
        a.HasUpdate == b.HasUpdate && a.IsUnbound == b.IsUnbound &&
        a.GitHubResult == b.GitHubResult && a.WorkshopResult == b.WorkshopResult &&
        a.CandidateSource == b.CandidateSource &&
        a.ToggleBlockReason == b.ToggleBlockReason && a.IsLockedByDependents == b.IsLockedByDependents &&
        SameEdge(a.OwnDisabledPrereq, b.OwnDisabledPrereq) && SameEdge(a.OwnMissing, b.OwnMissing) &&
        SameEdge(a.OwnOtherIssue, b.OwnOtherIssue) && SameEdge(a.CausingDisabledBlock, b.CausingDisabledBlock) &&
        a.InboundActiveBroken.Length == b.InboundActiveBroken.Length &&
        a.InboundActiveBroken.Zip(b.InboundActiveBroken).All(p => SameEdge(p.First, p.Second)) &&
        a.OwnVersionMismatch == b.OwnVersionMismatch && a.CausingVersionMismatch == b.CausingVersionMismatch;

    bool NeonHighlighted(NeonWorkbenchRow row) =>
        string.Equals(highlightedModId, row.Mod.Id, StringComparison.OrdinalIgnoreCase);

    void RememberNeonPageRow(NeonWorkbenchRow row, Border element, bool isAltRow) =>
        neonPageRows[row.Mod.Manifest] = new(row, element, currentSnapshot?.GameRunning == true,
            NeonHighlighted(row), GetInlineToggleStatus(row.Mod.Id), isAltRow);

    bool TryBuildPinnedVisualPage(NeonWorkbenchRow[] filtered, out NeonWorkbenchRow[] page, out int totalPages)
    {
        page = [];
        totalPages = Math.Max(1, (filtered.Length + ModPageSizeLimit - 1) / ModPageSizeLimit);
        var hold = deferredVisualSortHold;
        if (hold == null || currentSnapshot == null)
            return false;

        if (neonExplicitPage ||
            activeTab != "workbench" ||
            workbenchMode != "list" ||
            hold.Filter != activeFilter ||
            hold.Search != searchBox.Text ||
            hold.SortBy != sortBy ||
            !string.Equals(hold.GameRoot, currentSnapshot.GameRoot, StringComparison.OrdinalIgnoreCase) ||
            neonModPage != hold.PinnedPage)
        {
            ClearVisualSortHold();
            return false;
        }

        var byId = filtered
            .GroupBy(r => r.Mod.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var allById = currentSnapshot.AllRows
            .GroupBy(r => r.Mod.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var pinned = new List<NeonWorkbenchRow>(hold.PinnedPageIds.Length);
        foreach (string id in hold.PinnedPageIds)
        {
            if (byId.TryGetValue(id, out var row))
                pinned.Add(row);
            else if (id.Equals(hold.AnchorModId, StringComparison.OrdinalIgnoreCase) &&
                     allById.TryGetValue(id, out var anchorRow))
                pinned.Add(anchorRow);
        }
        if (pinned.Count == 0 || !pinned.Any(r => r.Mod.Id.Equals(hold.AnchorModId, StringComparison.OrdinalIgnoreCase)))
        {
            ClearVisualSortHold();
            return false;
        }

        totalPages = Math.Max(totalPages, hold.PinnedPage);
        neonModPage = hold.PinnedPage;
        page = pinned.ToArray();
        return true;
    }

    void ReconcileNeonListPage(NeonWorkbenchRow[] filtered, bool cascade)
    {
        int previousPage = neonModPage;
        NeonWorkbenchRow[] page;
        int pages;
        if (!TryBuildPinnedVisualPage(filtered, out page, out pages))
        {
            pages = Math.Max(1, (filtered.Length + ModPageSizeLimit - 1) / ModPageSizeLimit);
            // If a selected row on the current page moves during sort/filter/toggle, keep it reachable.
            if (!neonExplicitPage && selectedModId != null &&
                neonPageRows.Values.Any(x => x.Row.Mod.Id.Equals(selectedModId, StringComparison.OrdinalIgnoreCase)))
            {
                int selectedIndex = Array.FindIndex(filtered, x => x.Mod.Id.Equals(selectedModId, StringComparison.OrdinalIgnoreCase));
                if (selectedIndex >= 0) neonModPage = selectedIndex / ModPageSizeLimit + 1;
            }
            neonModPage = Math.Clamp(neonModPage, 1, pages);
            page = filtered.Skip((neonModPage - 1) * ModPageSizeLimit).Take(ModPageSizeLimit).ToArray();
        }
        neonFullPage = page;
        neonFilteredRows = filtered;
        if (neonExplicitPage || previousPage != neonModPage)
            neonRevealedCount = 0;
        int selectedIndexOnPage = neonExplicitPage || selectedModId == null ? -1 :
            Array.FindIndex(page, r => r.Mod.Id.Equals(selectedModId, StringComparison.OrdinalIgnoreCase));
        neonRevealedCount = Math.Min(page.Length, Math.Max(NeonInitialModRows,
            Math.Max(neonRevealedCount, RevealCountForIndex(selectedIndexOnPage))));
        page = page.Take(neonRevealedCount).ToArray();
        var ids = page.Select(x => x.Mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in neonPageRows.Where(kv => !ids.Contains(kv.Value.Row.Mod.Id)).Select(kv => kv.Key).ToArray())
        {
            DebugRowLifecycleEvent?.Invoke(neonPageRows[key].Row.Mod.Id, "detach");
            deskContentStack.Children.Remove(neonPageRows[key].Element);
            neonPageRows.Remove(key);
        }

        var oldById = neonPageRows.Values
            .GroupBy(x => x.Row.Mod.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var desired = new List<UIElement>(page.Length + 1);
        // Maintain the existing ID-keyed visual map only for the currently realized rows.
        var oldVisuals = visibleRowVisuals.ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        visibleRowVisuals.Clear();
        bool runningNow = currentSnapshot?.GameRunning == true;
        for (int i = 0; i < page.Length; i++)
        {
            var row = page[i];
            bool isAltRow = (i % 2) == 1;
            Border element;
            if (neonPageRows.TryGetValue(row.Mod.Manifest, out var old) &&
                old.Running == runningNow &&
                old.IsAltRow == isAltRow &&
                old.Highlighted == NeonHighlighted(row) &&
                old.InlineStatus == GetInlineToggleStatus(row.Mod.Id) &&
                SameVisualRow(old.Row, row) &&
                oldVisuals.TryGetValue(row.Mod.Id, out var visuals) && ReferenceEquals(visuals.Outer, old.Element))
            {
                element = old.Element;
                visuals.Check.IsChecked = checkedModFolders.Contains(row.Mod.Folder);
                visibleRowVisuals[row.Mod.Id] = visuals;
            }
            else if (oldById.TryGetValue(row.Mod.Id, out var sameIdOld) &&
                     oldVisuals.TryGetValue(row.Mod.Id, out var existingVisual) &&
                     ReferenceEquals(existingVisual.Outer, sameIdOld.Element))
            {
                if (!string.Equals(sameIdOld.Row.Mod.Manifest, row.Mod.Manifest, StringComparison.OrdinalIgnoreCase))
                    neonPageRows.Remove(sameIdOld.Row.Mod.Manifest);
                UpdateModRowInPlace(existingVisual, row, isAltRow);
                element = existingVisual.Outer;
                visibleRowVisuals[row.Mod.Id] = existingVisual;
            }
            else
            {
                if (old != null)
                {
                    DebugRowLifecycleEvent?.Invoke(row.Mod.Id, "detach");
                    deskContentStack.Children.Remove(old.Element);
                }
                element = BuildModRowElement(row, isAltRow);
                if (cascade) NeonMotion.PlayCascadeReveal(this, element, i);
            }
            RememberNeonPageRow(row, element, isAltRow);
            desired.Add(element);
        }
        if (neonRevealedCount < neonFullPage.Length)
        {
            neonRevealHint ??= NeonWidgets.Text("", 12, NeonPalette.InkSecondary);
            neonRevealHint.Margin = new Thickness(14, 8, 14, 8);
            UpdateNeonRevealHint();
            desired.Add(neonRevealHint);
        }
        if (pages > 1)
        {
            EnsureNeonPagePager();
            neonCurrentTotalPages = pages;
            neonPageLabel!.Text = $"第 {neonModPage} / {pages} 页（每页上限 {ModPageSizeLimit} 项）";
            neonPageFirst!.Visibility = pages > 2 ? Visibility.Visible : Visibility.Collapsed;
            neonPageLast!.Visibility = pages > 2 ? Visibility.Visible : Visibility.Collapsed;
            neonPageFirst.IsEnabled = neonModPage > 1;
            neonPagePrevious!.IsEnabled = neonModPage > 1;
            neonPageNext!.IsEnabled = neonModPage < pages;
            neonPageLast.IsEnabled = neonModPage < pages;
            desired.Add(neonPagePager!);
            listSummaryMeta.Text += $" · 第 {neonModPage}/{pages} 页";
            neonTopPagerHost.Visibility = Visibility.Visible;
            neonTopPagePrev.IsEnabled = neonModPage > 1;
            neonTopPageNext.IsEnabled = neonModPage < pages;
        }
        else
        {
            neonCurrentTotalPages = 1;
            neonTopPagerHost.Visibility = Visibility.Collapsed;
        }

        var keep = desired.ToHashSet();
        for (int i = deskContentStack.Children.Count - 1; i >= 0; i--)
            if (!keep.Contains(deskContentStack.Children[i]))
            {
                if (deskContentStack.Children[i] is Border rb && rb.Tag is string rId)
                    DebugRowLifecycleEvent?.Invoke(rId, "detach");
                deskContentStack.Children.RemoveAt(i);
            }
        for (int i = 0; i < desired.Count; i++)
        {
            if (i < deskContentStack.Children.Count && ReferenceEquals(deskContentStack.Children[i], desired[i])) continue;
            int oldIndex = deskContentStack.Children.IndexOf(desired[i]);
            if (oldIndex >= 0)
            {
                if (desired[i] is Border mb && mb.Tag is string mId)
                    DebugRowLifecycleEvent?.Invoke(mId, "move-detach");
                deskContentStack.Children.RemoveAt(oldIndex);
            }
            if (desired[i] is Border ib && ib.Tag is string iId)
                DebugRowLifecycleEvent?.Invoke(iId, "insert");
            deskContentStack.Children.Insert(i, desired[i]);
        }
        UpdateRowSelectionVisualsOnly();
        QueueNeonPageReveal(onlyIfNoScrollbar: true);
    }

    static int RevealCountForIndex(int index) =>
        ((index + NeonRevealBatchSize) / NeonRevealBatchSize) * NeonRevealBatchSize;

    void UpdateNeonRevealHint() =>
        neonRevealHint!.Text = $"向下滚动继续加载 · 本页已显示 {neonRevealedCount} / {neonFullPage.Length} 项";

    void QueueNeonPageReveal(bool onlyIfNoScrollbar = false)
    {
        if (neonRevealQueued || neonRevealedCount >= neonFullPage.Length || activeTab != "workbench")
            return;
        neonRevealQueued = true;
        int scrollRequest = neonListScrollRequest;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            neonRevealQueued = false;
            if (activeTab != "workbench" || !deskScrollViewer.IsVisible || deskScrollViewer.ViewportHeight <= 0)
                return;
            if (scrollRequest != neonListScrollRequest)
            {
                QueueNeonPageReveal(onlyIfNoScrollbar: true);
                return;
            }

            double remaining = deskScrollViewer.ScrollableHeight - deskScrollViewer.VerticalOffset;
            if ((!onlyIfNoScrollbar && remaining <= NeonRevealDistance) || deskScrollViewer.ScrollableHeight <= 0)
                AppendNeonPageRows(neonRevealedCount + NeonRevealBatchSize);
        }));
    }

    void AppendNeonPageRows(int count)
    {
        int end = Math.Min(count, neonFullPage.Length);
        if (end <= neonRevealedCount) return;
        for (int i = neonRevealedCount; i < end; i++)
        {
            var row = neonFullPage[i];
            bool alt = i % 2 == 1;
            var element = BuildModRowElement(row, alt);
            RememberNeonPageRow(row, element, alt);
            DebugRowLifecycleEvent?.Invoke(row.Mod.Id, "insert");
            deskContentStack.Children.Insert(i, element);
        }

        neonRevealedCount = end;
        if (end == neonFullPage.Length)
            deskContentStack.Children.Remove(neonRevealHint!);
        else
            UpdateNeonRevealHint();
        UpdateRowSelectionVisualsOnly();
        UpdateBatchDock(neonFilteredRows);
        QueueNeonPageReveal(onlyIfNoScrollbar: true);
    }

    void EnsureNeonPagePager()
    {
        if (neonPagePager != null) return;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        neonPageLabel = NeonWidgets.Text("", 12, NeonPalette.InkSecondary);
        neonPageLabel.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(neonPageLabel);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        neonPageFirst = NeonWidgets.CreateStyledButton(this, "首页", "NeonSecondaryButton",
            () => ChangeNeonModPage(1), "xs");
        neonPageFirst.Margin = new Thickness(0, 0, 6, 0);
        neonPagePrevious = NeonWidgets.CreateStyledButton(this, "上一页", "NeonSecondaryButton",
            () => ChangeNeonModPage(neonModPage - 1), "xs");
        neonPagePrevious.Margin = new Thickness(0, 0, 6, 0);
        neonPageNext = NeonWidgets.CreateStyledButton(this, "下一页", "NeonSecondaryButton",
            () => ChangeNeonModPage(neonModPage + 1), "xs");
        neonPageLast = NeonWidgets.CreateStyledButton(this, "末页", "NeonSecondaryButton",
            () => ChangeNeonModPage(neonCurrentTotalPages), "xs");
        neonPageLast.Margin = new Thickness(6, 0, 0, 0);
        buttons.Children.Add(neonPageFirst);
        buttons.Children.Add(neonPagePrevious);
        buttons.Children.Add(neonPageNext);
        buttons.Children.Add(neonPageLast);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        neonPagePager = new Border { Background = NeonPalette.BgGround, BorderBrush = NeonPalette.BorderSubtle,
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 10, 14, 10), Child = grid };
    }

    internal void ChangeNeonModPage(int page, bool animateSettle = false, bool preserveScroll = false)
    {
        neonModPage = Math.Max(1, page);
        neonExplicitPage = true;
        try { RenderWorkbenchContent(preserveScroll: preserveScroll, animateSettle: animateSettle); }
        finally { neonExplicitPage = false; }
    }

    void EnsureNeonPageForMod(string modId)
    {
        if (currentSnapshot == null || workbenchMode != "list") return;
        int currentIndex = Array.FindIndex(neonFullPage, r => r.Mod.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (currentIndex >= 0)
        {
            AppendNeonPageRows(RevealCountForIndex(currentIndex));
            return;
        }

        var rows = neonFilteredRows;
        int index = Array.FindIndex(rows, r => r.Mod.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        int page = index / ModPageSizeLimit + 1;
        if (page != neonModPage) ChangeNeonModPage(page);
        AppendNeonPageRows(RevealCountForIndex(index % ModPageSizeLimit));
    }
}
