#nullable enable

using gView.Framework.Core.Data;
using System;
using System.Collections.Generic;
using System.Linq;

namespace gView.Framework.Core.Carto
{
    /// <summary>
    /// A (feature or label) renderer that only draws a part of the features and can
    /// restrict the query to them, eg. a Value Map renderer without "all other values"
    /// at a scale level that leaves out some classes.
    /// <see cref="IFeatureRenderer.PrepareQueryFilter"/> still only adds fields; the
    /// restriction is combined by the caller (layer filter, labels in the same query).
    /// </summary>
    public interface IQueryRestrictionRenderer
    {
        /// <summary>
        /// Which features the renderer needs at this map scale:
        /// <see cref="QueryRestriction.AllFeatures"/> if it can't (or shouldn't) restrict the query.
        /// </summary>
        QueryRestriction GetQueryRestriction(IFeatureLayer layer, double mapScale);
    }

    public enum QueryRestrictionKind
    {
        /// <summary>every feature is needed: the query is not restricted</summary>
        AllFeatures,
        /// <summary>no feature is needed (eg. no group item active at this scale): no query at all</summary>
        NoFeatures,
        /// <summary>only the features of <see cref="QueryRestriction.WhereClause"/> are needed</summary>
        Where
    }

    /// <summary>
    /// Which features a renderer (or the renderers sharing one query) needs.
    /// </summary>
    public sealed class QueryRestriction
    {
        private QueryRestriction(QueryRestrictionKind kind, string? whereClause = null)
        {
            Kind = kind;
            WhereClause = whereClause;
        }

        public static readonly QueryRestriction AllFeatures = new(QueryRestrictionKind.AllFeatures);
        public static readonly QueryRestriction NoFeatures = new(QueryRestrictionKind.NoFeatures);

        public static QueryRestriction Where(string whereClause)
            => String.IsNullOrWhiteSpace(whereClause)
                ? throw new ArgumentException("Empty where clause")
                : new QueryRestriction(QueryRestrictionKind.Where, whereClause);

        public QueryRestrictionKind Kind { get; }

        /// <summary>only set for <see cref="QueryRestrictionKind.Where"/></summary>
        public string? WhereClause { get; }

        public bool IsAllFeatures => Kind == QueryRestrictionKind.AllFeatures;
        public bool IsNoFeatures => Kind == QueryRestrictionKind.NoFeatures;

        /// <summary>
        /// The features needed by at least one of the parts:
        /// <list type="bullet">
        /// <item>one part needs all features → <see cref="AllFeatures"/></item>
        /// <item>no part needs any feature (or there are no parts) → <see cref="NoFeatures"/></item>
        /// <item>otherwise → the where clauses joined with OR</item>
        /// </list>
        /// </summary>
        public static QueryRestriction Or(IEnumerable<QueryRestriction> parts)
        {
            var list = parts.ToArray();

            if (list.Any(part => part.IsAllFeatures))
            {
                return AllFeatures;
            }

            var whereClauses = list
                .Where(part => part.Kind == QueryRestrictionKind.Where)
                .Select(part => part.WhereClause!)
                .Distinct()
                .ToArray();

            return whereClauses.Length switch
            {
                0 => NoFeatures,
                1 => Where(whereClauses[0]),
                _ => Where(String.Join(" OR ", whereClauses.Select(w => $"({w})")))
            };
        }

        /// <summary>
        /// The restriction of the renderers that share one query (feature renderer and the
        /// labels in the same pass). A renderer that doesn't implement
        /// <see cref="IQueryRestrictionRenderer"/> needs all features; null entries (eg. no
        /// label renderer) are skipped. No renderer at all: the query is not restricted.
        /// </summary>
        public static QueryRestriction ForRenderers(IFeatureLayer layer, double mapScale, IEnumerable<IRenderer?> renderers)
        {
            var parts = renderers
                .Where(renderer => renderer is not null)
                .Select(renderer => renderer is IQueryRestrictionRenderer restrictionRenderer
                    ? restrictionRenderer.GetQueryRestriction(layer, mapScale)
                    : AllFeatures)
                .ToArray();

            return parts.Length == 0
                ? AllFeatures
                : Or(parts);
        }

        /// <summary>
        /// The where clause of a query with this restriction: "(where) AND (restriction)".
        /// Unchanged for <see cref="AllFeatures"/> (and <see cref="NoFeatures"/>, that isn't queried at all).
        /// </summary>
        public string Combine(string? whereClause)
            => Kind != QueryRestrictionKind.Where
                ? whereClause ?? String.Empty
                : String.IsNullOrWhiteSpace(whereClause)
                    ? WhereClause!
                    : $"({whereClause}) AND ({WhereClause})";

        /// <summary>
        /// Restricts the query of the filter (<see cref="Combine"/>); false for <see cref="NoFeatures"/>:
        /// nothing to query, the caller skips the query.
        /// </summary>
        public bool ApplyTo(Data.Filters.IQueryFilter filter)
        {
            if (IsNoFeatures)
            {
                return false;
            }
            if (Kind == QueryRestrictionKind.Where)
            {
                filter.WhereClause = Combine(filter.WhereClause);
            }
            return true;
        }
    }
}
