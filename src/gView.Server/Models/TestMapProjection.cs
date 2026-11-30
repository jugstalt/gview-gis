namespace gView.Server.Models;

/// <summary>A projection of the admin test map for OpenLayers: proj4 definition and axis orientation ("enu"/"neu")</summary>
public record TestMapProjection(string Proj4, string Axis);
