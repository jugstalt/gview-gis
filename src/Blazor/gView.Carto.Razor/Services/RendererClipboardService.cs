using gView.Carto.Core.Services.Abstraction;
using gView.Framework.Core.Carto;
using gView.Framework.Core.Geometry;

namespace gView.Carto.Razor.Services;

public class RendererClipboardService : IRendererClipboard
{
    private GeometryType _layerGeometryType = GeometryType.Unknown;

    public IRenderer? Renderer { get; private set; }

    public event Action? Changed;

    public void Copy(IRenderer renderer, GeometryType layerGeometryType)
    {
        var previous = Renderer;
        Renderer = (IRenderer)renderer.Clone();
        previous?.Release();  // the clipboard's own clone: pasting always clones it again
        _layerGeometryType = layerGeometryType;
        Changed?.Invoke();
    }

    public bool CanPaste(Type rendererKind, GeometryType layerGeometryType)
        => Renderer is not null
        && rendererKind.IsInstanceOfType(Renderer)
        && (Renderer is ILabelRenderer
            || _layerGeometryType == GeometryType.Unknown
            || layerGeometryType == GeometryType.Unknown
            || _layerGeometryType == layerGeometryType);
}
