using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace CanvasDesktop.Overlays;

internal enum OverviewCardMode { Simple, Detailed, Live }
internal readonly record struct OverviewCardInput(Guid Id, PlaceholderAnnotation Card, OverviewCardMode Mode,
    bool LiveReady = true, long StaggerDelay = 0, bool DetailReady = true);

/// <summary>Visible-only, UI-thread transition state. Images are immutable borrowed snapshots.</summary>
internal sealed class OverviewCardTransitions
{
    internal const long DurationMs = 150;
    private sealed class Entry
    {
        public Guid Id;
        public OverviewCardMode Target;
        public double Detail, Live, FromDetail, FromLive;
        public long Started;
        public ImageSource? Image;
        public ImageSource? Logo;
        public System.Windows.Rect? LogoBounds;
        public bool ImageIsOverlay;
        public string Title = "";
        public bool Moving;
    }
    private readonly Dictionary<Guid, Entry> _entries = new();
    private readonly HashSet<Guid> _seen = new();
    private readonly List<Guid> _removed = new();
    public bool IsAnimating => _entries.Values.Any(e => e.Moving);
    public bool HasPendingLiveSources { get; private set; }
    internal int RetainedImages => _entries.Values.Count(e => e.Image != null);

    public bool NeedsLiveUnderlay(Guid id) => _entries.TryGetValue(id, out var e) && e.Live > 0;

    public IReadOnlyList<PlaceholderAnnotation> Update(IReadOnlyList<OverviewCardInput> inputs, long now)
    {
        HasPendingLiveSources = false;
        _seen.Clear();
        var result = new List<PlaceholderAnnotation>();
        foreach (var input in inputs)
        {
            _seen.Add(input.Id);
            if (!_entries.TryGetValue(input.Id, out var e))
            {
                var initial = input.Mode == OverviewCardMode.Detailed && !input.DetailReady ? OverviewCardMode.Simple : input.Mode;
                e = new Entry {
                    Id = input.Id,
                    Target = initial,
                    Detail = initial == OverviewCardMode.Detailed ? 1 : 0,
                    Live = input.Mode == OverviewCardMode.Live ? 1 : 0 };
                _entries.Add(input.Id, e);
                if (input.Mode == OverviewCardMode.Live)
                {
                    OverviewCardImageCache.Default.Demote(input.Id);
                }
            }
            Advance(e, now);
            if (input.Card.Image != null)
            {
                e.Image = input.Card.Image;
                e.ImageIsOverlay = input.Card.ImageIsOverlay;
            }
            if (input.Mode != OverviewCardMode.Live)
            {
                e.Logo = input.Card.Logo;
                e.LogoBounds = input.Card.LogoBounds;
            }
            if (input.Card.Title.Length > 0) e.Title = input.Card.Title;
            // If a native window has already been manually minimized there are
            // no underlying pixels to fade from. Show its card without a hole.
            if (input.Mode != OverviewCardMode.Live && !input.LiveReady && e.Live > 0)
            {
                e.Target = input.Mode == OverviewCardMode.Detailed && !input.DetailReady ? OverviewCardMode.Simple : input.Mode;
                e.Live = 0;
                e.Detail = e.Target == OverviewCardMode.Detailed ? 1 : 0;
                e.Moving = false;
            }
            // A restored window remains covered until its live DWM source is registered.
            if (input.Mode != e.Target && (input.Mode != OverviewCardMode.Live || input.LiveReady)
                && (input.Mode != OverviewCardMode.Detailed || input.DetailReady))
            {
                e.FromDetail = e.Detail; e.FromLive = e.Live;
                e.Target = input.Mode; e.Started = now + Math.Max(0, input.StaggerDelay); e.Moving = true;
            }
            if (!e.Moving && e.Target != OverviewCardMode.Detailed) e.Image = null;
            if (input.Mode == OverviewCardMode.Live && !input.LiveReady && e.Live < 1)
                HasPendingLiveSources = true;
            double cover = 1 - e.Live;
            if (cover <= 0)
            {
                e.Logo = null;
                // A fully live card renders natively, but its peek activation
                // border is a WPF overlay and must stay in the frame.
                if (input.Card.PeekProgress is { } peek)
                    result.Add(input.Card with { Title = e.Title, Image = e.Image, Opacity = 1,
                        ImageOpacity = 1, LabelOpacity = 0, Logo = null, LogoBounds = null,
                        ImageIsOverlay = false, PeekProgress = peek });
                continue;
            }
            double detail = Math.Clamp(e.Detail / cover, 0, 1);
            // Stagger the two title treatments through a plain rectangle so
            // the bitmap's title and the simplified title never overlap.
            double imageOpacity = Math.Max(0, detail * 2 - 1);
            double labelOpacity = Math.Max(0, 1 - detail * 2);
            result.Add(input.Card with { Title = e.Title, Image = e.Image, Opacity = cover,
                ImageOpacity = imageOpacity, LabelOpacity = labelOpacity, Logo = e.Logo,
                LogoBounds = e.LogoBounds, ImageIsOverlay = e.ImageIsOverlay });
        }
        _removed.Clear();
        foreach (var id in _entries.Keys)
            if (!_seen.Contains(id)) _removed.Add(id);
        foreach (var id in _removed) _entries.Remove(id);
        return result;
    }

    private static void Advance(Entry e, long now)
    {
        if (!e.Moving) return;
        if (now < e.Started) return;
        double t = Math.Clamp((double)(now - e.Started) / DurationMs, 0, 1);
        double eased = t * t * (3 - 2 * t);
        e.Detail = e.FromDetail + ((e.Target == OverviewCardMode.Detailed ? 1 : 0) - e.FromDetail) * eased;
        e.Live = e.FromLive + ((e.Target == OverviewCardMode.Live ? 1 : 0) - e.FromLive) * eased;
        if (t >= 1)
        {
            e.Moving = false;
            if (e.Target == OverviewCardMode.Live)
            {
                OverviewCardImageCache.Default.Demote(e.Id);
            }
        }
    }

    public void Clear()
    {
        _entries.Clear();
        _seen.Clear();
        _removed.Clear();
        HasPendingLiveSources = false;
    }
}
