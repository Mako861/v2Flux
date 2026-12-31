using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using ServiceLib.Common;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Shared DataGrid and ScrollViewer layout helpers used across all v2Flux views.
/// </summary>
public static class V2FluxGridUtils
{
    private static bool _scrollBarsInstalled;

    /// <summary>
    /// Semi.Avalonia sets Grid.RowSpan/Grid.ColumnSpan as local values inside the
    /// ControlTemplates of both DataGrid (PART_RowsPresenter: 2, 3) and ScrollViewer
    /// (PART_ContentPresenter: 2, 2), causing content to draw underneath the scrollbars.
    /// Style setters cannot override template-local values, so adjust them once on
    /// TemplateAppliedEvent for every DataGrid and every non-auto-hiding ScrollViewer.
    /// </summary>
    public static void InstallNonOverlappingScrollBars()
    {
        if (_scrollBarsInstalled)
        {
            return;
        }
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<DataGrid>(OnDataGridTemplateApplied);
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<ScrollViewer>(OnScrollViewerTemplateApplied);
        _scrollBarsInstalled = true;
    }

    private static void OnDataGridTemplateApplied(DataGrid grid, TemplateAppliedEventArgs e)
    {
        if (e.NameScope.Find<DataGridRowsPresenter>("PART_RowsPresenter") is { } rows)
        {
            Grid.SetRowSpan(rows, 1);
            Grid.SetColumnSpan(rows, 2);
        }
        if (e.NameScope.Find<ScrollBar>("PART_HorizontalScrollbar") is { } hScroll)
        {
            hScroll.AllowAutoHide = false;
        }
        if (e.NameScope.Find<ScrollBar>("PART_VerticalScrollbar") is { } vScroll)
        {
            vScroll.AllowAutoHide = false;
        }
    }

    private static void OnScrollViewerTemplateApplied(ScrollViewer sv, TemplateAppliedEventArgs e)
    {
        if (sv.AllowAutoHide)
        {
            return;
        }
        if (e.NameScope.Find<Avalonia.Controls.Presenters.ScrollContentPresenter>("PART_ContentPresenter") is { } presenter)
        {
            Grid.SetRowSpan(presenter, 1);
            Grid.SetColumnSpan(presenter, 1);
        }
        if (e.NameScope.Find<ScrollBar>("PART_VerticalScrollBar") is { } vScroll)
        {
            vScroll.AllowAutoHide = false;
        }
        if (e.NameScope.Find<ScrollBar>("PART_HorizontalScrollBar") is { } hScroll)
        {
            hScroll.AllowAutoHide = false;
        }
    }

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
