using gView.Blazor.Models.Dialogs;
using gView.Framework.Cartography.Rendering.TileScales;

namespace gView.Carto.Razor.Components.Dialogs.Models;

public class TileScaleRendererDialogModel : IDialogResultItem
{
    public TileScaleRendererPlan? Plan { get; set; }
    public string LayerName { get; set; } = "";
    public bool Labels { get; set; }
}
