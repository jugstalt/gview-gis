#nullable enable

using gView.Framework.Cartography.Rendering.Abstractions;
using gView.Framework.Core.Carto;
using gView.Framework.Core.Data;
using System;
using System.Collections.Generic;
using System.Linq;

namespace gView.Framework.Cartography.Rendering.TileScales
{
    public enum TileScalePlanStatus
    {
        /// <summary>a new renderer item is created for this level</summary>
        New,
        /// <summary>an existing item is bound to this level, its scale range changes</summary>
        Adjusted,
        /// <summary>an existing item already fits this level</summary>
        Unchanged,
        /// <summary>an existing item can't be assigned to any level, it is kept as it is</summary>
        Unmatched,
        /// <summary>the layer is not visible at this level, no item is created</summary>
        OutsideVisibility,
        /// <summary>the layer is visible, but there is no renderer to copy from</summary>
        NoSource
    }

    public class TileScalePlanEntry
    {
        internal TileScalePlanEntry(
                TileScaleLevel? level,
                TileScalePlanStatus status,
                string rendererName,
                double minimumScale,
                double maximumScale,
                IRendererGroupItem? existingItem = null,
                IRenderer? source = null,
                TileScaleLevel? sourceLevel = null)
        {
            Level = level;
            Status = status;
            RendererName = rendererName;
            MinimumScale = minimumScale;
            MaximumScale = maximumScale;
            ExistingItem = existingItem;
            Source = source;
            SourceLevel = sourceLevel;
        }

        public TileScaleLevel? Level { get; }
        public TileScalePlanStatus Status { get; }
        public string RendererName { get; }

        /// <summary>resulting scale range (0 = open)</summary>
        public double MinimumScale { get; }
        public double MaximumScale { get; }

        /// <summary>for <see cref="TileScalePlanStatus.New"/>: the level that is copied, null: the current renderer</summary>
        public TileScaleLevel? SourceLevel { get; }

        internal IRendererGroupItem? ExistingItem { get; }
        internal IRenderer? Source { get; }

        public string RangeText => TileScaleLevel.FormatRange(MinimumScale, MaximumScale);
    }

    /// <summary>
    /// Converts a layer renderer into a scale dependent (label) renderer with one item per
    /// map tile scale, or synchronizes an existing scale dependent renderer with the tile
    /// scales (add missing levels, adjust ranges). <see cref="Create"/> only plans (preview),
    /// <see cref="Build"/> creates a new renderer, the source renderer is never modified.
    /// </summary>
    public class TileScaleRendererPlan
    {
        private readonly IRenderer _renderer;

        private TileScaleRendererPlan(IRenderer renderer, bool isConversion, IReadOnlyList<TileScalePlanEntry> entries)
        {
            _renderer = renderer;
            IsConversion = isConversion;
            Entries = entries;
        }

        /// <summary>
        /// true: the renderer is copied into a new scale dependent renderer,
        /// false: an existing scale dependent renderer is synchronized
        /// </summary>
        public bool IsConversion { get; }

        public IReadOnlyList<TileScalePlanEntry> Entries { get; }

        public bool HasChanges => Entries.Any(e => e.Status is TileScalePlanStatus.New or TileScalePlanStatus.Adjusted);

        public int Count(TileScalePlanStatus status) => Entries.Count(e => e.Status == status);

        /// <summary>
        /// One line, eg. "convert: 5 levels" or "sync: 2 new, 3 adjusted, 1 unmatched"
        /// </summary>
        public string Summary
        {
            get
            {
                if (IsConversion)
                {
                    int levels = Count(TileScalePlanStatus.New);
                    return levels > 0
                        ? $"convert: {levels} level{(levels == 1 ? "" : "s")}"
                        : "not visible at any tile scale";
                }

                var parts = new List<string>();
                if (Count(TileScalePlanStatus.New) is int created and > 0) parts.Add($"{created} new");
                if (Count(TileScalePlanStatus.Adjusted) is int adjusted and > 0) parts.Add($"{adjusted} adjusted");
                if (Count(TileScalePlanStatus.Unmatched) is int unmatched and > 0) parts.Add($"{unmatched} unmatched");
                if (Count(TileScalePlanStatus.NoSource) is int noSource and > 0) parts.Add($"{noSource} without source");

                return HasChanges
                    ? $"sync: {String.Join(", ", parts)}"
                    : parts.Count > 0 ? $"up to date ({String.Join(", ", parts)})" : "up to date";
            }
        }

        public static bool IsScaleDependentRenderer(IRenderer? renderer)
            => renderer is ScaleDependentRenderer or ScaleDependentLabelRenderer;

        public static TileScaleRendererPlan Create(
                IRenderer renderer,
                IEnumerable<double> tileScales,
                double visibleMinimumScale = 0,
                double visibleMaximumScale = 0)
        {
            ArgumentNullException.ThrowIfNull(renderer);

            if (renderer is not IFeatureRenderer && renderer is not ILabelRenderer)
            {
                throw new ArgumentException("Renderer is not a feature or label renderer");
            }

            var levels = TileScaleLevel.Create(tileScales);
            bool IsVisible(TileScaleLevel level) => level.IsInside(visibleMinimumScale, visibleMaximumScale);

            var entries = new List<TileScalePlanEntry>();

            if (!IsScaleDependentRenderer(renderer))
            {
                foreach (var level in levels.OrderByDescending(l => l.Scale))
                {
                    entries.Add(IsVisible(level)
                        ? new TileScalePlanEntry(level, TileScalePlanStatus.New, renderer.Name, level.MinimumScale, level.MaximumScale, source: renderer)
                        : new TileScalePlanEntry(level, TileScalePlanStatus.OutsideVisibility, "", level.MinimumScale, level.MaximumScale));
                }

                return new TileScaleRendererPlan(renderer, true, entries);
            }

            var items = ((IGroupRenderer)renderer).RendererItems
                .Where(i => i?.Renderer is not null)
                .ToArray();

            var matches = items
                .Select(item => (item, level: Match(item, levels)))
                .ToArray();

            var matchedLevels = matches
                .Where(m => m.level is not null)
                .Select(m => m.level!)
                .Distinct()
                .ToArray();

            foreach (var level in levels.OrderByDescending(l => l.Scale))
            {
                var levelItems = matches.Where(m => m.level == level).Select(m => m.item).ToArray();

                if (levelItems.Length > 0)
                {
                    foreach (var item in levelItems)
                    {
                        var scaledependent = item as IScaledependent;
                        bool unchanged = scaledependent is not null
                            && level.HasRange(scaledependent.MinimumScale, scaledependent.MaximumScale)
                            && item is ITileScaleItem tileScaleItem
                            && level.IsScale(tileScaleItem.TileScale);

                        entries.Add(new TileScalePlanEntry(
                            level,
                            unchanged ? TileScalePlanStatus.Unchanged : TileScalePlanStatus.Adjusted,
                            item.Renderer!.Name,
                            level.MinimumScale,
                            level.MaximumScale,
                            existingItem: item));
                    }
                }
                else if (!IsVisible(level))
                {
                    entries.Add(new TileScalePlanEntry(level, TileScalePlanStatus.OutsideVisibility, "", level.MinimumScale, level.MaximumScale));
                }
                else
                {
                    var sourceLevel = Nearest(level, matchedLevels);
                    if (sourceLevel is null)
                    {
                        entries.Add(new TileScalePlanEntry(level, TileScalePlanStatus.NoSource, "", level.MinimumScale, level.MaximumScale));
                        continue;
                    }

                    foreach (var sourceItem in matches.Where(m => m.level == sourceLevel).Select(m => m.item))
                    {
                        entries.Add(new TileScalePlanEntry(
                            level,
                            TileScalePlanStatus.New,
                            sourceItem.Renderer!.Name,
                            level.MinimumScale,
                            level.MaximumScale,
                            source: sourceItem.Renderer,
                            sourceLevel: sourceLevel));
                    }
                }
            }

            foreach (var item in matches.Where(m => m.level is null).Select(m => m.item))
            {
                var scaledependent = item as IScaledependent;
                entries.Add(new TileScalePlanEntry(
                    null,
                    TileScalePlanStatus.Unmatched,
                    item.Renderer!.Name,
                    scaledependent?.MinimumScale ?? 0,
                    scaledependent?.MaximumScale ?? 0,
                    existingItem: item));
            }

            return new TileScaleRendererPlan(renderer, false, entries);
        }

        /// <summary>
        /// Creates the new scale dependent (label) renderer. Existing items keep their
        /// order (draw order inside a level), new items are appended.
        /// </summary>
        public IRenderer Build()
        {
            IGroupRenderer group;
            if (IsConversion)
            {
                group = _renderer is IFeatureRenderer
                    ? new ScaleDependentRenderer()
                    : new ScaleDependentLabelRenderer();
            }
            else
            {
                group = (IGroupRenderer)Activator.CreateInstance(_renderer.GetType())!;

                foreach (var item in ((IGroupRenderer)_renderer).RendererItems.Where(i => i?.Renderer is not null))
                {
                    var entry = Entries.FirstOrDefault(e => e.ExistingItem == item);
                    var scaledependent = item as IScaledependent;

                    AddItem(group,
                            item.Renderer!,
                            entry?.Level is not null ? entry.MinimumScale : scaledependent?.MinimumScale ?? 0,
                            entry?.Level is not null ? entry.MaximumScale : scaledependent?.MaximumScale ?? 0,
                            entry?.Level?.Scale ?? (item as ITileScaleItem)?.TileScale ?? 0);
                }
            }

            foreach (var entry in Entries.Where(e => e.Status == TileScalePlanStatus.New && e.Source is not null))
            {
                AddItem(group, entry.Source!, entry.MinimumScale, entry.MaximumScale, entry.Level!.Scale);
            }

            if (_renderer is IFeatureRenderer featureRenderer && group is IFeatureRenderer groupFeatureRenderer)
            {
                groupFeatureRenderer.UseReferenceScale = featureRenderer.UseReferenceScale;
            }

            return (IRenderer)group;
        }

        #region Helper

        private static void AddItem(IGroupRenderer group, IRenderer renderer, double minimumScale, double maximumScale, double tileScale)
        {
            var clone = renderer.Clone() as IRenderer
                ?? throw new InvalidOperationException($"Can't clone renderer {renderer.Name}");

            var item = group.RendererItems.Create(clone);
            if (item is IScaledependent scaledependent)
            {
                scaledependent.MinimumScale = minimumScale;
                scaledependent.MaximumScale = maximumScale;
            }
            if (item is ITileScaleItem tileScaleItem)
            {
                tileScaleItem.TileScale = tileScale;
            }

            group.RendererItems.Add(item);
        }

        /// <summary>
        /// 1. the stored tile scale, 2. the level whose scale is inside the item range
        /// (several: the one nearest to the middle of the range). Items without any
        /// range can't be assigned.
        /// </summary>
        internal static TileScaleLevel? Match(IRendererGroupItem item, IReadOnlyList<TileScaleLevel> levels)
        {
            if (item is ITileScaleItem tileScaleItem && tileScaleItem.TileScale > 0)
            {
                var level = levels.FirstOrDefault(l => l.IsScale(tileScaleItem.TileScale));
                if (level is not null)
                {
                    return level;
                }
            }

            if (item is not IScaledependent scaledependent)
            {
                return null;
            }

            double min = scaledependent.MinimumScale, max = scaledependent.MaximumScale;
            if (min <= 1 && max <= 1)
            {
                return null;
            }

            var candidates = levels.Where(l => l.IsInside(min, max)).ToArray();
            if (candidates.Length <= 1)
            {
                return candidates.FirstOrDefault();
            }

            double lower = min > 1 ? min : candidates.Min(l => l.Scale);
            double upper = max > 1 ? max : candidates.Max(l => l.Scale);
            double center = Math.Sqrt(lower * upper);

            return candidates
                .OrderBy(l => Math.Abs(Math.Log(l.Scale) - Math.Log(center)))
                .ThenBy(l => l.Scale)
                .First();
        }

        private static TileScaleLevel? Nearest(TileScaleLevel level, IEnumerable<TileScaleLevel> candidates)
            => candidates
                .OrderBy(l => Math.Abs(Math.Log(l.Scale) - Math.Log(level.Scale)))
                .ThenBy(l => l.Scale)
                .FirstOrDefault();

        #endregion
    }

    public static class TileScaleVisibility
    {
        /// <summary>
        /// The scale range a layer (and its group layers) is visible in, for labels
        /// combined with the label scale range. Values &lt;= 1 are open.
        /// </summary>
        public static (double minimumScale, double maximumScale) VisibleRange(ILayer layer, bool labels)
        {
            double min = 0, max = 0;

            void Restrict(double lMin, double lMax)
            {
                if (lMin > 1)
                {
                    min = Math.Max(min, lMin);
                }
                if (lMax > 1)
                {
                    max = max > 1 ? Math.Min(max, lMax) : lMax;
                }
            }

            for (ILayer? l = layer; l is not null; l = l.GroupLayer)
            {
                Restrict(l.MinimumScale, l.MaximumScale);
            }

            if (labels)
            {
                Restrict(layer.MinimumLabelScale, layer.MaximumLabelScale);
            }

            return (min, max);
        }
    }
}
