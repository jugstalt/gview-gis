using gView.Blazor.Models.Dialogs;
using gView.Framework.Cartography.Rendering.TileScales;

namespace gView.Carto.Razor.Components.Dialogs.Models;

public class TileScaleLayersDialogModel : IDialogResultItem
{
    public List<TileScaleLayerRow> Rows { get; set; } = [];

    public bool Features { get; set; } = true;
    public bool Labels { get; set; } = true;

    public class TileScaleLayerRow
    {
        public string Name { get; set; } = "";
        public required TileScaleLayerPlan Plan { get; set; }
        public bool Selected { get; set; }
    }
}
