using Avalonia.Controls;
using ServiceLib.Common;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Shared DataGrid layout helpers used across all v2Flux tables.
/// </summary>
public static class V2FluxGridUtils
{
    public static void AutofitColumns(params DataGrid?[] grids)
    {
        foreach (var grid in grids)
        {
            if (grid is null)
            {
                continue;
            }
            try
            {
                foreach (var column in grid.Columns)
                {
                    column.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
                }
            }
            catch (Exception ex)
            {
                Logging.SaveLog("V2FluxGridUtils.AutofitColumns", ex);
            }
        }
    }
}
