using gView.Carto.Core;
using gView.Carto.Core.Extensions;
using gView.Carto.Core.Reflection;
using gView.Carto.Core.Services.Abstraction;
using gView.Carto.Razor.Components.Dialogs;
using gView.Carto.Razor.Components.Dialogs.Models;
using gView.Framework.Blazor.Models;
using gView.Framework.Carto.Abstraction;
using gView.Framework.Cartography;
using gView.Framework.Cartography.Rendering.TileScales;
using gView.Framework.Core.Common;
using gView.Framework.Core.Data;
using gView.Framework.Core.UI;

namespace gView.Carto.Plugins.CartoTools;

/// <summary>
/// Converts/syncs the renderers of many layers with the map Tile Scales at once.
/// Preselected: the layers of the selected TOC group, the selected layer or all layers.
/// </summary>
[RegisterPlugIn("6B0E3C51-2A8F-4C1D-9E57-3F0B7D2A91C4")]
[RestorePointAction(RestoreAction.SetRestorePointOnClick)]
internal class TileScaleRenderers : ICartoButton
{
    public string Name => "Tile Scale Renderers";

    public string ToolTip => "Convert/sync the renderers of many layers with the map Tile Scales";

    public string Icon => "basic:table";

    public CartoToolTarget Target => CartoToolTarget.Map;

    public int SortOrder => 10;

    public void Dispose()
    {
    }

    public bool IsVisible(ICartoApplicationScopeService scope)
        => !scope.Document.Readonly
        && (scope.Document.Map as Map)?.TileScales.Length > 0;

    public bool IsDisabled(ICartoApplicationScopeService scope) => false;

    async public Task<bool> OnClick(ICartoApplicationScopeService scope)
    {
        if (scope.Document.Map is not Map map || map.TOC is null || map.TileScales.Length == 0)
        {
            return false;
        }

        var selected = scope.SelectedTocTreeNode?.Value;
        var preselected = selected switch
        {
            null => null,
            _ when selected.IsGroupElement() => map.TOC.GetChildElements(selected, true).ToHashSet(),
            _ => new HashSet<ITocElement>([selected])
        };

        var rows = map.TOC.Elements
            .Where(e => !e.IsGroupElement())
            .SelectMany(e => e.Layers.OfType<IFeatureLayer>().Select(layer => (element: e, layer)))
            .Where(r => r.layer.FeatureRenderer is not null || r.layer.LabelRenderer is not null)
            .Select(r => new TileScaleLayersDialogModel.TileScaleLayerRow()
            {
                Name = r.element.FullName().Replace("/", " > "),
                Plan = TileScaleLayerPlan.Create(r.layer, map.TileScales),
                Selected = preselected is null || preselected.Contains(r.element)
            })
            .ToList();

        var model = await scope.ShowModalDialog(
            typeof(TileScaleLayersDialog),
            "Tile Scale Renderers",
            new TileScaleLayersDialogModel() { Rows = rows },
            new ModalDialogOptions()
            {
                Width = ModalDialogWidth.ExtraExtraLarge
            });

        if (model is null)
        {
            return false;
        }

        int changed = 0;
        foreach (var row in model.Rows.Where(r => r.Selected))
        {
            if (row.Plan.Apply(model.Features, model.Labels))
            {
                changed++;
            }
        }

        if (changed > 0)
        {
            await scope.EventBus.FireRefreshContentTreeAsync();
            await scope.EventBus.FireRefreshMapAsync();
        }

        return true;
    }
}
