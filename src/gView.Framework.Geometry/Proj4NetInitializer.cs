using Proj4Net.Core;
using Proj4Net.Core.Parser;

namespace gView.Framework.Geometry;

/// <summary>
/// Proj4Net initializes two static lookups lazily and not thread-safe:
/// <list type="bullet">
/// <item><see cref="Proj4Keyword.SupportedParameters"/> is published before it is sorted, so a parallel
/// <c>BinarySearch</c> fails with "proj parameter is not supported".</item>
/// <item>The projection registry shared by all <see cref="CoordinateReferenceSystemFactory"/> instances is
/// published empty and filled afterwards (under a lock, but read without one), so a parallel lookup fails
/// with "Unknown projection: merc".</item>
/// </list>
/// Both happen only when the first transformations are created on several threads at once (server start,
/// parallel tests). The static constructor runs exactly once (CLR guarantee); calling
/// <see cref="EnsureInitialized"/> before the first parse initializes both lookups on one thread.
/// </summary>
internal static class Proj4NetInitializer
{
    static Proj4NetInitializer()
    {
        _ = Proj4Keyword.SupportedParameters;
        _ = new CoordinateReferenceSystemFactory().CreateFromParameters("init", ["+proj=merc", "+ellps=WGS84", "+units=m"]);
    }

    public static void EnsureInitialized() { }
}
