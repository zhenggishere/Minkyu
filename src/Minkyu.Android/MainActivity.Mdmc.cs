using System.Collections.Concurrent;
using Android.Content.Res;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using AndroidX.RecyclerView.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;
using Google.Android.Material.TextField;
using Orientation = Android.Widget.Orientation;
using Path = System.IO.Path;
using View = Android.Views.View;

namespace Minkyu.Manager;

public sealed partial class MainActivity
{
    private bool mdmc;
    private string mdmcQuery = "";
    private string mdmcCharter = "";
    private string mdmcSort = "latest";
    private bool mdmcRankedOnly;
    private int mdmcPage = 1;
    private int mdmcTotalPages = 1;
    private int mdmcTotal;
    private bool mdmcLoading;
    private bool mdmcShowingPreview;
    private string mdmcError = "";
    private long mdmcRequestSeq;
    private bool suppressMdmcTextChanged;
    private List<MdmcChart> mdmcCharts = new();
    private readonly object mdmcCoverGate = new();
    private readonly Dictionary<string, Bitmap> mdmcCovers = new(StringComparer.Ordinal);
    private readonly Queue<string> mdmcCoverOrder = new();
    private readonly HashSet<string> mdmcMissingCovers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<Bitmap?>> mdmcCoverInFlight = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim mdmcCoverLock = new(4);
    private readonly HashSet<string> mdmcInstalledIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> mdmcInstalledNames = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? mdmcSearchCts;
    private MdmcAdapter? mdmcAdapter;
    private RecyclerView? mdmcList;
    private TextInputEditText? mdmcSearchInput;
    private MaterialButton? mdmcClearBtn;
    private LinearProgressIndicator? mdmcProgressBar;
    private TextView? mdmcPageLabel;
    private TextView? mdmcStateLabel;
    private MaterialButton? mdmcPrevBtn, mdmcNextBtn;
    private readonly Dictionary<string, MaterialButton> mdmcSortChips = new(StringComparer.OrdinalIgnoreCase);
    private MaterialButton? mdmcRankedChip;
    private MaterialButton? mdmcCharterChip;

    private void OpenMdmc()
    {
        if (busy) return;
        mdmc = true;
        settings = false;
        setup = false;
        RebuildMdmcInstalledCache();
        Render();
        if (mdmcCharts.Count == 0 && !mdmcLoading)
            _ = FetchMdmcPage(1, debounceMs: 0, scrollToTop: false);
    }

    private void CloseMdmc()
    {
        mdmc = false;
        CancelMdmcSearch();
        mdmcAdapter = null;
        mdmcList = null;
        mdmcSearchInput = null;
        mdmcClearBtn = null;
        mdmcProgressBar = null;
        mdmcPageLabel = null;
        mdmcStateLabel = null;
        mdmcPrevBtn = null;
        mdmcNextBtn = null;
        mdmcSortChips.Clear();
        mdmcRankedChip = null;
        mdmcCharterChip = null;
    }

    private void CancelMdmcSearch()
    {
        Interlocked.Increment(ref mdmcRequestSeq);
        try { mdmcSearchCts?.Cancel(); } catch { }
        try { mdmcSearchCts?.Dispose(); } catch { }
        mdmcSearchCts = null;
    }

    private void RebuildMdmcInstalledCache()
    {
        mdmcInstalledIds.Clear();
        mdmcInstalledNames.Clear();
        foreach (var item in store.Read())
        {
            if (!string.IsNullOrWhiteSpace(item.MdmcId))
                mdmcInstalledIds.Add(item.MdmcId.Trim());
            if (!string.IsNullOrWhiteSpace(item.Name))
                mdmcInstalledNames.Add(item.Name.Trim());
        }
    }

    private MaterialButton FilterChip(string label, bool active, Action onClick)
    {
        var btn = new MaterialButton(this, null, Resource.Attribute.materialButtonOutlinedStyle)
        {
            Text = label,
            Enabled = !busy
        };
        btn.SetAllCaps(false);
        btn.SetTextSize(Android.Util.ComplexUnitType.Sp, 12);
        btn.SetMinWidth(0);
        btn.SetMinimumWidth(0);
        btn.SetPadding(D(12), 0, D(12), 0);
        ApplyChipStyle(btn, active);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void ApplyChipStyle(MaterialButton btn, bool active)
    {
        var primary = ThemeColor(Resource.Attribute.colorPrimary);
        var onPrimary = ThemeColor(Resource.Attribute.colorOnPrimary);
        var onSurface = ThemeColor(Resource.Attribute.colorOnSurface);
        var outline = ThemeColor(Resource.Attribute.colorOutline);
        if (active)
        {
            btn.BackgroundTintList = ColorStateList.ValueOf(primary);
            btn.SetTextColor(onPrimary);
            btn.StrokeWidth = 0;
        }
        else
        {
            btn.BackgroundTintList = ColorStateList.ValueOf(Color.Transparent);
            btn.SetTextColor(onSurface);
            btn.StrokeColor = ColorStateList.ValueOf(outline);
            btn.StrokeWidth = D(1);
        }
    }

    private void UpdateMdmcFilterChips()
    {
        foreach (var pair in mdmcSortChips)
            ApplyChipStyle(pair.Value, string.Equals(mdmcSort, pair.Key, StringComparison.OrdinalIgnoreCase));
        if (mdmcRankedChip != null)
            ApplyChipStyle(mdmcRankedChip, mdmcRankedOnly);
        if (mdmcCharterChip != null)
        {
            var hasCharter = !string.IsNullOrWhiteSpace(mdmcCharter);
            mdmcCharterChip.Text = hasCharter ? $"Charter: {mdmcCharter} ✕" : "Charter";
            ApplyChipStyle(mdmcCharterChip, hasCharter);
        }
    }

    private void PromptCharterFilter()
    {
        if (busy) return;
        var container = new FrameLayout(this);
        container.SetPadding(D(20), D(12), D(20), 0);
        var inputLayout = new TextInputLayout(this) { Hint = "Charter name (e.g. Kariya, Flash)" };
        var edit = new TextInputEditText(this) { Text = mdmcCharter };
        edit.SetSingleLine(true);
        inputLayout.AddView(edit);
        container.AddView(inputLayout);

        new MaterialAlertDialogBuilder(this)
            .SetTitle("Filter by charter")!
            .SetView(container)!
            .SetNeutralButton("Clear", (_, _) =>
            {
                if (string.IsNullOrEmpty(mdmcCharter)) return;
                mdmcCharter = "";
                mdmcPage = 1;
                UpdateMdmcFilterChips();
                TriggerMdmcSearch(debounceMs: 0, scrollToTop: true);
            })!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .SetPositiveButton("Apply", (_, _) =>
            {
                mdmcCharter = (edit.Text ?? "").Trim();
                mdmcPage = 1;
                UpdateMdmcFilterChips();
                TriggerMdmcSearch(debounceMs: 0, scrollToTop: true);
            })!
            .Show();
    }

    private void SelectCharterFilter(string charter)
    {
        if (busy || string.IsNullOrWhiteSpace(charter)) return;
        mdmcCharter = charter.Trim();
        mdmcQuery = "";
        mdmcPage = 1;
        if (mdmcSearchInput != null)
        {
            suppressMdmcTextChanged = true;
            mdmcSearchInput.Text = "";
            suppressMdmcTextChanged = false;
        }
        UpdateClearButtonVisibility();
        UpdateMdmcFilterChips();
        TriggerMdmcSearch(debounceMs: 0, scrollToTop: true);
    }

    private void UpdateClearButtonVisibility()
    {
        if (mdmcClearBtn != null)
            mdmcClearBtn.Visibility = string.IsNullOrEmpty(mdmcQuery) ? ViewStates.Gone : ViewStates.Visible;
    }

    private void TriggerMdmcSearch(int debounceMs, bool scrollToTop)
    {
        mdmcPage = 1;
        mdmcError = "";
        if (MdmcClient.TryGetCachedSearch(mdmcQuery, mdmcCharter, mdmcSort, mdmcRankedOnly, 1, out var cached))
        {
            CancelMdmcSearch();
            mdmcLoading = false;
            mdmcShowingPreview = false;
            mdmcCharts = cached.Charts.ToList();
            mdmcPage = cached.Page;
            mdmcTotalPages = cached.TotalPages;
            mdmcTotal = cached.Total;
            RefreshMdmcUi(listChanged: true, scrollToTop: scrollToTop);
            return;
        }

        // Instant incremental filtering from already-known charts while the debounced server query runs.
        if (!string.IsNullOrEmpty(mdmcQuery) || !string.IsNullOrEmpty(mdmcCharter) || mdmcRankedOnly)
        {
            var preview = MdmcClient.FilterLocal(mdmcQuery, mdmcCharter, mdmcSort, mdmcRankedOnly);
            mdmcCharts = preview;
            mdmcShowingPreview = true;
            mdmcTotalPages = 1;
            mdmcTotal = 0;
            mdmcLoading = true;
            RefreshMdmcUi(listChanged: true, scrollToTop: scrollToTop);
        }

        _ = FetchMdmcPage(1, debounceMs: debounceMs, scrollToTop: scrollToTop);
    }

    private void RenderMdmc()
    {
        RebuildMdmcInstalledCache();
        mdmcSortChips.Clear();

        var searchRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        searchRow.SetPadding(D(16), D(4), D(16), D(4));
        searchRow.SetGravity(GravityFlags.CenterVertical);

        var inputLayout = new TextInputLayout(this) { Hint = "Search songs, artists, or charters" };
        mdmcSearchInput = new TextInputEditText(this) { Text = mdmcQuery, ImeOptions = ImeAction.Search };
        mdmcSearchInput.SetSingleLine(true);
        mdmcSearchInput.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
        inputLayout.AddView(mdmcSearchInput);
        searchRow.AddView(inputLayout, new LinearLayout.LayoutParams(0, -2, 1) { RightMargin = D(6) });

        mdmcClearBtn = new MaterialButton(this, null, Resource.Attribute.materialButtonOutlinedStyle)
        {
            Text = "✕",
            Enabled = !busy,
            ContentDescription = "Clear search"
        };
        mdmcClearBtn.SetAllCaps(false);
        mdmcClearBtn.SetMinWidth(0);
        mdmcClearBtn.SetMinimumWidth(D(42));
        mdmcClearBtn.SetPadding(D(10), 0, D(10), 0);
        mdmcClearBtn.Click += (_, _) =>
        {
            if (mdmcSearchInput == null) return;
            mdmcSearchInput.Text = "";
            mdmcSearchInput.RequestFocus();
        };
        UpdateClearButtonVisibility();
        searchRow.AddView(mdmcClearBtn, new LinearLayout.LayoutParams(-2, D(44)));

        mdmcSearchInput.TextChanged += (_, _) =>
        {
            if (suppressMdmcTextChanged) return;
            var next = (mdmcSearchInput.Text ?? "").Trim();
            if (string.Equals(next, mdmcQuery, StringComparison.Ordinal)) return;
            mdmcQuery = next;
            UpdateClearButtonVisibility();
            TriggerMdmcSearch(debounceMs: next.Length == 0 ? 120 : 280, scrollToTop: true);
        };

        mdmcSearchInput.EditorAction += (_, e) =>
        {
            if (e.ActionId is ImeAction.Search or ImeAction.Done)
            {
                mdmcQuery = (mdmcSearchInput.Text ?? "").Trim();
                UpdateClearButtonVisibility();
                HideKeyboard(mdmcSearchInput);
                TriggerMdmcSearch(debounceMs: 0, scrollToTop: true);
                e.Handled = true;
            }
        };
        page.AddView(searchRow, new LinearLayout.LayoutParams(-1, -2));

        var filterScroll = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false };
        var filterRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        filterRow.SetPadding(D(16), D(2), D(16), D(6));
        filterRow.SetGravity(GravityFlags.CenterVertical);

        void AddSortChip(string label, string key)
        {
            var chip = FilterChip(label, string.Equals(mdmcSort, key, StringComparison.OrdinalIgnoreCase), () =>
            {
                if (string.Equals(mdmcSort, key, StringComparison.OrdinalIgnoreCase)) return;
                mdmcSort = key;
                UpdateMdmcFilterChips();
                TriggerMdmcSearch(debounceMs: 0, scrollToTop: true);
            });
            mdmcSortChips[key] = chip;
            filterRow.AddView(chip, new LinearLayout.LayoutParams(-2, D(36)) { RightMargin = D(6) });
        }

        AddSortChip("Latest", "latest");
        AddSortChip("Likes", "likes");
        AddSortChip("Downloads", "downloads");
        AddSortChip("Plays", "plays");

        mdmcRankedChip = FilterChip("Ranked", mdmcRankedOnly, () =>
        {
            mdmcRankedOnly = !mdmcRankedOnly;
            UpdateMdmcFilterChips();
            TriggerMdmcSearch(debounceMs: 0, scrollToTop: true);
        });
        filterRow.AddView(mdmcRankedChip, new LinearLayout.LayoutParams(-2, D(36)) { RightMargin = D(6) });

        var charterLabel = string.IsNullOrWhiteSpace(mdmcCharter) ? "Charter" : $"Charter: {mdmcCharter} ✕";
        mdmcCharterChip = FilterChip(charterLabel, !string.IsNullOrWhiteSpace(mdmcCharter), () =>
        {
            if (!string.IsNullOrWhiteSpace(mdmcCharter))
            {
                mdmcCharter = "";
                UpdateMdmcFilterChips();
                TriggerMdmcSearch(debounceMs: 0, scrollToTop: true);
            }
            else
            {
                PromptCharterFilter();
            }
        });
        filterRow.AddView(mdmcCharterChip, new LinearLayout.LayoutParams(-2, D(36)));

        filterScroll.AddView(filterRow);
        page.AddView(filterScroll, new LinearLayout.LayoutParams(-1, -2));

        mdmcProgressBar = new LinearProgressIndicator(this) { Indeterminate = true };
        mdmcProgressBar.Visibility = mdmcLoading ? ViewStates.Visible : ViewStates.Invisible;
        page.AddView(mdmcProgressBar, new LinearLayout.LayoutParams(-1, D(3)));

        var content = new FrameLayout(this);
        mdmcList = new RecyclerView(this);
        mdmcList.SetLayoutManager(new LinearLayoutManager(this));
        mdmcList.SetItemViewCacheSize(16);
        mdmcAdapter = new MdmcAdapter(this);
        mdmcList.SetAdapter(mdmcAdapter);
        content.AddView(mdmcList, new FrameLayout.LayoutParams(-1, -1));

        mdmcStateLabel = Text("", 15);
        mdmcStateLabel.Gravity = GravityFlags.Center;
        mdmcStateLabel.SetPadding(D(24), D(24), D(24), D(24));
        content.AddView(mdmcStateLabel, new FrameLayout.LayoutParams(-1, -1));
        page.AddView(content, new LinearLayout.LayoutParams(-1, 0, 1));

        var pager = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        pager.SetPadding(D(16), D(8), D(16), D(8));
        pager.SetGravity(GravityFlags.CenterVertical);
        mdmcPrevBtn = ActionButton("Prev", () =>
        {
            if (mdmcPage > 1 && !mdmcLoading)
                _ = FetchMdmcPage(mdmcPage - 1, debounceMs: 0, scrollToTop: true);
        }, secondary: true);
        mdmcPageLabel = Text($"Page {mdmcPage} / {mdmcTotalPages}", 13);
        mdmcPageLabel.Gravity = GravityFlags.Center;
        mdmcNextBtn = ActionButton("Next", () =>
        {
            if (mdmcPage < mdmcTotalPages && !mdmcLoading)
                _ = FetchMdmcPage(mdmcPage + 1, debounceMs: 0, scrollToTop: true);
        }, secondary: true);
        pager.AddView(mdmcPrevBtn, new LinearLayout.LayoutParams(-2, -2));
        pager.AddView(mdmcPageLabel, new LinearLayout.LayoutParams(0, -2, 1));
        pager.AddView(mdmcNextBtn, new LinearLayout.LayoutParams(-2, -2));
        page.AddView(pager, new LinearLayout.LayoutParams(-1, -2));

        RefreshMdmcUi(listChanged: true, scrollToTop: false);
    }

    private void HideKeyboard(View view)
    {
        var imm = GetSystemService(InputMethodService) as InputMethodManager;
        imm?.HideSoftInputFromWindow(view.WindowToken, HideSoftInputFlags.None);
    }

    private bool IsMdmcChartInstalled(MdmcChart chart)
    {
        if (!string.IsNullOrWhiteSpace(chart.Id) && mdmcInstalledIds.Contains(chart.Id.Trim()))
            return true;
        var title = (chart.Title ?? "").Trim();
        if (title.Length > 0 && mdmcInstalledNames.Contains(title))
            return true;
        var romanized = (chart.TitleRomanized ?? "").Trim();
        if (romanized.Length > 0 && mdmcInstalledNames.Contains(romanized))
            return true;
        return false;
    }

    private void RefreshMdmcUi(bool listChanged = false, bool scrollToTop = false)
    {
        if (!mdmc || IsDestroyed || IsFinishing) return;
        if (listChanged)
        {
            mdmcAdapter?.SetItems(mdmcCharts);
            if (scrollToTop && mdmcCharts.Count > 0)
                mdmcList?.ScrollToPosition(0);
        }
        if (mdmcProgressBar != null)
            mdmcProgressBar.Visibility = mdmcLoading ? ViewStates.Visible : ViewStates.Invisible;
        if (mdmcPageLabel != null)
        {
            mdmcPageLabel.Text = mdmcShowingPreview
                ? "Filtering…"
                : mdmcTotal > 0 ? $"Page {mdmcPage} / {mdmcTotalPages} ({mdmcTotal})" : $"Page {mdmcPage} / {mdmcTotalPages}";
        }
        if (mdmcPrevBtn != null)
            mdmcPrevBtn.Enabled = !busy && !mdmcLoading && !mdmcShowingPreview && mdmcPage > 1;
        if (mdmcNextBtn != null)
            mdmcNextBtn.Enabled = !busy && !mdmcLoading && !mdmcShowingPreview && mdmcPage < mdmcTotalPages;
        if (mdmcStateLabel != null)
        {
            if (mdmcLoading && mdmcCharts.Count == 0)
            {
                mdmcStateLabel.Text = string.IsNullOrEmpty(mdmcQuery) ? "Loading MDMC charts…" : $"Searching \"{mdmcQuery}\"…";
                mdmcStateLabel.Visibility = ViewStates.Visible;
            }
            else if (!string.IsNullOrEmpty(mdmcError) && mdmcCharts.Count == 0)
            {
                mdmcStateLabel.Text = mdmcError;
                mdmcStateLabel.Visibility = ViewStates.Visible;
            }
            else if (!mdmcLoading && mdmcCharts.Count == 0)
            {
                mdmcStateLabel.Text = "No charts found.";
                mdmcStateLabel.Visibility = ViewStates.Visible;
            }
            else
            {
                mdmcStateLabel.Visibility = ViewStates.Gone;
            }
        }
    }

    private async Task FetchMdmcPage(int targetPage, int debounceMs = 0, bool scrollToTop = false)
    {
        var query = mdmcQuery;
        var charter = mdmcCharter;
        var sort = mdmcSort;
        var rankedOnly = mdmcRankedOnly;

        if (debounceMs == 0 && MdmcClient.TryGetCachedSearch(query, charter, sort, rankedOnly, targetPage, out var cached))
        {
            CancelMdmcSearch();
            mdmcCharts = cached.Charts.ToList();
            mdmcPage = cached.Page;
            mdmcTotalPages = cached.TotalPages;
            mdmcTotal = cached.Total;
            mdmcShowingPreview = false;
            mdmcLoading = false;
            mdmcError = "";
            RefreshMdmcUi(listChanged: true, scrollToTop: scrollToTop);
            return;
        }

        var seq = Interlocked.Increment(ref mdmcRequestSeq);
        try { mdmcSearchCts?.Cancel(); } catch { }
        try { mdmcSearchCts?.Dispose(); } catch { }
        var cts = new CancellationTokenSource();
        mdmcSearchCts = cts;
        var token = cts.Token;

        mdmcLoading = true;
        mdmcError = "";
        RefreshMdmcUi(listChanged: false);
        try
        {
            if (debounceMs > 0)
                await Task.Delay(debounceMs, token);
            if (token.IsCancellationRequested || seq != Interlocked.Read(ref mdmcRequestSeq) || IsDestroyed || IsFinishing)
                return;

            var result = await MdmcClient.SearchAsync(query, charter, sort, rankedOnly, targetPage, token);
            if (token.IsCancellationRequested || seq != Interlocked.Read(ref mdmcRequestSeq) || IsDestroyed || IsFinishing)
                return;

            mdmcCharts = result.Charts.ToList();
            mdmcPage = result.Page;
            mdmcTotalPages = result.TotalPages;
            mdmcTotal = result.Total;
            mdmcShowingPreview = false;
            mdmcLoading = false;
            RunOnUiThread(() =>
            {
                if (seq == Interlocked.Read(ref mdmcRequestSeq))
                    RefreshMdmcUi(listChanged: true, scrollToTop: scrollToTop);
            });
        }
        catch (System.OperationCanceledException) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || seq != Interlocked.Read(ref mdmcRequestSeq) || IsDestroyed || IsFinishing)
                return;
            mdmcError = "Couldn't load MDMC: " + ex.Message;
            mdmcShowingPreview = false;
            mdmcLoading = false;
            Log("MDMC search failed: " + ex);
            RunOnUiThread(() =>
            {
                if (seq == Interlocked.Read(ref mdmcRequestSeq))
                    RefreshMdmcUi(listChanged: false);
            });
        }
    }

    private async void DownloadMdmcChart(MdmcChart chart)
    {
        if (busy || IsMdmcChartInstalled(chart)) return;
        operation = $"Downloading {chart.Title}…";
        await Work(async () =>
        {
            var tempFile = Path.Combine(CacheDir!.AbsolutePath, "mdmc-" + Guid.NewGuid().ToString("N") + ".mdm");
            try
            {
                Log($"Downloading MDMC chart {chart.Id} ({chart.Title})...");
                await MdmcClient.DownloadToFileAsync(chart.Id, tempFile, (done, total) =>
                {
                    var mb = done / 1024.0 / 1024.0;
                    var text = total is > 0
                        ? $"Downloading {chart.Title} · {mb:F1} / {total.Value / 1024.0 / 1024.0:F1} MB"
                        : $"Downloading {chart.Title} · {mb:F1} MB";
                    RunOnUiThread(() =>
                    {
                        if (!busy || IsDestroyed || IsFinishing || status == null) return;
                        status.Text = text;
                        status.Visibility = ViewStates.Visible;
                    });
                }, CancellationToken.None);

                RunOnUiThread(() =>
                {
                    if (busy && !IsDestroyed && !IsFinishing && status != null)
                        status.Text = $"Importing {chart.Title}…";
                });
                using var input = File.OpenRead(tempFile);
                var item = store.Import(input, chart.Id);
                RunOnUiThread(RebuildMdmcInstalledCache);
                notice = $"Added \"{item.Name}\" to your library.";
                Log("MDMC chart imported: " + item.Name);
            }
            finally
            {
                if (File.Exists(tempFile))
                    File.Delete(tempFile);
            }
        });
    }

    private static string FormatCount(int count)
        => count >= 1000 ? $"{count / 1000.0:F1}k" : count.ToString();

    private bool TryGetCachedCover(string id, out Bitmap? bitmap)
    {
        lock (mdmcCoverGate)
            return mdmcCovers.TryGetValue(id, out bitmap);
    }

    private bool IsCoverMissing(string id)
    {
        lock (mdmcCoverGate)
            return mdmcMissingCovers.Contains(id);
    }

    private async Task LoadMdmcCover(MdmcHolder holder, MdmcChart chart, CancellationToken cancellation)
    {
        try
        {
            if (TryGetCachedCover(chart.Id, out var cached) && cached != null)
            {
                if (holder.Chart?.Id == chart.Id && !cancellation.IsCancellationRequested && !IsDestroyed)
                    holder.Cover.SetImageBitmap(cached);
                return;
            }
            if (IsCoverMissing(chart.Id)) return;

            var target = D(56);
            var bitmap = await mdmcCoverInFlight.GetOrAdd(chart.Id, id => FetchAndDecodeMdmcCoverAsync(id, target));
            if (bitmap == null || cancellation.IsCancellationRequested || IsDestroyed || IsFinishing)
                return;

            RunOnUiThread(() =>
            {
                if (holder.Chart?.Id == chart.Id && !cancellation.IsCancellationRequested && !IsDestroyed && !IsFinishing)
                    holder.Cover.SetImageBitmap(bitmap);
            });
        }
        catch (System.OperationCanceledException) { }
        catch { }
    }

    private async Task<Bitmap?> FetchAndDecodeMdmcCoverAsync(string id, int target)
    {
        try
        {
            await mdmcCoverLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (TryGetCachedCover(id, out var existing) && existing != null)
                    return existing;
                var bytes = await MdmcClient.FetchCoverAsync(id, CancellationToken.None).ConfigureAwait(false);
                if (bytes == null || bytes.Length == 0)
                {
                    lock (mdmcCoverGate)
                    {
                        if (mdmcMissingCovers.Count >= 256) mdmcMissingCovers.Clear();
                        mdmcMissingCovers.Add(id);
                    }
                    return null;
                }
                var bitmap = await Task.Run(() =>
                {
                    using var opts = new BitmapFactory.Options { InJustDecodeBounds = true };
                    BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, opts);
                    if (opts.OutWidth <= 0 || opts.OutHeight <= 0) return null;
                    var sample = 1;
                    while (Math.Max(opts.OutWidth, opts.OutHeight) / sample > target * 2 && sample < 32768) sample *= 2;
                    opts.InJustDecodeBounds = false;
                    opts.InSampleSize = sample;
                    opts.InPreferredConfig = Bitmap.Config.Rgb565;
                    return BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, opts);
                }).ConfigureAwait(false);
                if (bitmap == null) return null;
                lock (mdmcCoverGate)
                {
                    while (mdmcCovers.Count >= 72 && mdmcCoverOrder.Count > 0)
                        mdmcCovers.Remove(mdmcCoverOrder.Dequeue());
                    mdmcCovers[id] = bitmap;
                    mdmcCoverOrder.Enqueue(id);
                }
                return bitmap;
            }
            finally { mdmcCoverLock.Release(); }
        }
        catch { return null; }
        finally { mdmcCoverInFlight.TryRemove(id, out _); }
    }

    private sealed class MdmcAdapter(MainActivity activity) : RecyclerView.Adapter
    {
        private List<MdmcChart> items = new();

        public void SetItems(List<MdmcChart> values)
        {
            items = values;
            NotifyDataSetChanged();
        }

        public override int ItemCount => items.Count;

        public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int viewType)
        {
            var row = new LinearLayout(activity) { Orientation = Orientation.Horizontal };
            row.SetGravity(GravityFlags.CenterVertical);
            row.SetPadding(activity.D(16), activity.D(10), activity.D(12), activity.D(10));
            row.LayoutParameters = new RecyclerView.LayoutParams(-1, -2);

            var cover = new Google.Android.Material.ImageView.ShapeableImageView(activity);
            cover.SetScaleType(ImageView.ScaleType.CenterCrop);
            cover.SetImageResource(Resource.Drawable.ic_music_note);
            row.AddView(cover, new LinearLayout.LayoutParams(activity.D(56), activity.D(56)) { RightMargin = activity.D(12) });

            var text = new LinearLayout(activity) { Orientation = Orientation.Vertical };
            var title = activity.Text("", 15, true);
            title.SetMaxLines(2);
            title.Ellipsize = TextUtils.TruncateAt.End;

            var artist = activity.Text("", 13);
            artist.SetSingleLine(true);
            artist.Ellipsize = TextUtils.TruncateAt.End;

            var charter = activity.Text("", 12);
            charter.SetSingleLine(true);
            charter.Ellipsize = TextUtils.TruncateAt.End;
            charter.SetTextColor(activity.ThemeColor(Resource.Attribute.colorPrimary));
            charter.Clickable = true;
            charter.Focusable = true;
            charter.SetPadding(0, activity.D(2), activity.D(6), activity.D(2));

            var details = activity.Text("", 12);
            details.SetSingleLine(true);
            details.Ellipsize = TextUtils.TruncateAt.End;

            text.AddView(title);
            activity.Gap(text, 2);
            text.AddView(artist);
            text.AddView(charter);
            text.AddView(details);
            row.AddView(text, new LinearLayout.LayoutParams(0, -2, 1) { RightMargin = activity.D(8) });

            var downloadBtn = new MaterialButton(activity, null, Resource.Attribute.materialButtonOutlinedStyle)
            {
                Text = "Get"
            };
            downloadBtn.SetAllCaps(false);
            downloadBtn.SetMinWidth(activity.D(68));
            downloadBtn.SetPadding(activity.D(10), 0, activity.D(10), 0);
            row.AddView(downloadBtn, new LinearLayout.LayoutParams(-2, activity.D(40)));

            return new MdmcHolder(row, cover, title, artist, charter, details, downloadBtn);
        }

        public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
        {
            var view = (MdmcHolder)holder;
            var chart = items[position];
            view.CancelCover();
            view.Chart = chart;

            var displayTitle = !string.IsNullOrWhiteSpace(chart.TitleRomanized) && !string.Equals(chart.Title, chart.TitleRomanized, StringComparison.OrdinalIgnoreCase)
                ? $"{chart.Title} ({chart.TitleRomanized})"
                : chart.Title;
            view.Title.Text = displayTitle;
            view.Artist.Text = chart.Artist;
            if (string.IsNullOrWhiteSpace(chart.Charter))
            {
                view.Charter.Visibility = ViewStates.Gone;
            }
            else
            {
                view.Charter.Visibility = ViewStates.Visible;
                view.Charter.Text = "Charter: " + chart.Charter;
            }

            var parts = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(chart.Difficulties)) parts.Add("Lv. " + chart.Difficulties);
            parts.Add("♥ " + FormatCount(chart.Likes));
            if (chart.Downloads > 0) parts.Add("↓ " + FormatCount(chart.Downloads));
            if (chart.Ranked) parts.Add("Ranked");
            view.Details.Text = string.Join(" · ", parts);

            var already = activity.IsMdmcChartInstalled(chart);
            view.DownloadBtn.Text = already ? "Added" : "Get";
            view.DownloadBtn.Enabled = !activity.busy && !already;
            view.DownloadBtn.Alpha = already ? 0.45f : 1f;

            if (activity.TryGetCachedCover(chart.Id, out var bmp) && bmp != null)
                view.Cover.SetImageBitmap(bmp);
            else
            {
                view.Cover.SetImageResource(Resource.Drawable.ic_music_note);
                if (!activity.IsCoverMissing(chart.Id))
                {
                    view.CoverRequest = new CancellationTokenSource();
                    _ = activity.LoadMdmcCover(view, chart, view.CoverRequest.Token);
                }
            }

            if (!view.Bound)
            {
                view.Charter.Click += (_, _) =>
                {
                    if (view.Chart is { } current && !string.IsNullOrWhiteSpace(current.Charter))
                        activity.SelectCharterFilter(current.Charter);
                };
                view.DownloadBtn.Click += (_, _) =>
                {
                    if (view.Chart is { } current)
                        activity.DownloadMdmcChart(current);
                };
                view.Bound = true;
            }
        }

        public override void OnViewRecycled(Java.Lang.Object holder)
        {
            var view = (MdmcHolder)holder;
            view.CancelCover();
            view.Chart = null;
            view.Cover.SetImageDrawable(null);
            base.OnViewRecycled(holder);
        }
    }

    private sealed class MdmcHolder(View root, ImageView cover, TextView title, TextView artist, TextView charter, TextView details, MaterialButton downloadBtn) : RecyclerView.ViewHolder(root)
    {
        internal readonly ImageView Cover = cover;
        internal readonly TextView Title = title, Artist = artist, Charter = charter, Details = details;
        internal readonly MaterialButton DownloadBtn = downloadBtn;
        internal MdmcChart? Chart;
        internal bool Bound;
        internal CancellationTokenSource? CoverRequest;

        internal void CancelCover()
        {
            CoverRequest?.Cancel();
            CoverRequest?.Dispose();
            CoverRequest = null;
        }
    }
}
