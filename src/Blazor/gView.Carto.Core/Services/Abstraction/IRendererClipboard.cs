using gView.Framework.Core.Carto;
using gView.Framework.Core.Geometry;
using System;

namespace gView.Carto.Core.Services.Abstraction;

/// <summary>
/// In-memory clipboard for one (feature or label) renderer, per Carto session (scoped).
/// Used to copy the renderer of one scale dependent/group item into another item,
/// also of another layer.
/// </summary>
public interface IRendererClipboard
{
    /// <summary>Stores a clone of the renderer and the geometry type of its layer.</summary>
    void Copy(IRenderer renderer, GeometryType layerGeometryType);

    /// <summary>The copied renderer (not a clone; clone it before use).</summary>
    IRenderer? Renderer { get; }

    /// <summary>
    /// True, if there is a renderer of the same kind (feature/label) - feature renderers
    /// only for layers of the same geometry type.
    /// </summary>
    bool CanPaste(Type rendererKind, GeometryType layerGeometryType);

    event Action? Changed;
}
