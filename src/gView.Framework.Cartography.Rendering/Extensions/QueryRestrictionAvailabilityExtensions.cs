#nullable enable

using gView.Framework.Cartography.Rendering.QueryRestrictions;

namespace gView.Framework.Cartography.Rendering.Extensions;

public static class QueryRestrictionAvailabilityExtensions
{
    /// <summary>The hint shown next to the "query only features of these classes" option, empty if it can be used</summary>
    public static string Description(this QueryRestrictionAvailability availability)
        => availability switch
        {
            QueryRestrictionAvailability.Available => "",
            QueryRestrictionAvailability.AllOtherValues => "Not possible with \"All other values\": every feature is drawn.",
            QueryRestrictionAvailability.NoValueField => "Choose a value field first.",
            QueryRestrictionAvailability.FieldType => "Only for text and integer fields (Value Map) or numeric fields (Quantity).",
            QueryRestrictionAvailability.TooManyValues => $"Not used with more than {QueryRestrictionBuilder.MaxValues} classes.",
            QueryRestrictionAvailability.NoClasses => "No classes.",
            QueryRestrictionAvailability.CartographicMethod => "Only with the simple cartographic method.",
            _ => availability.ToString()
        };
}
