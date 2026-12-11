using System.Windows;
using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class TimelineView : UserControl
{
    public TimelineView(TimelineViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnViewSizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateResponsiveLayout(e.NewSize.Width);

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0)
            return;

        bool stackHeader = width < 920;
        HeaderRightColumn.Width = stackHeader ? new GridLength(0) : GridLength.Auto;
        Grid.SetRow(HeaderActionsPanel, stackHeader ? 1 : 0);
        Grid.SetColumn(HeaderActionsPanel, stackHeader ? 0 : 1);
        Grid.SetColumnSpan(HeaderActionsPanel, stackHeader ? 2 : 1);
        HeaderActionsPanel.HorizontalAlignment = stackHeader ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        HeaderActionsPanel.Margin = stackHeader ? new Thickness(0, 10, 0, 0) : new Thickness(0);

        bool stackToolbar = width < 960;
        ToolbarRightColumn.Width = stackToolbar ? new GridLength(0) : GridLength.Auto;
        Grid.SetRow(ToolbarActionsPanel, stackToolbar ? 1 : 0);
        Grid.SetColumn(ToolbarActionsPanel, stackToolbar ? 0 : 1);
        Grid.SetColumnSpan(ToolbarActionsPanel, stackToolbar ? 2 : 1);
        ToolbarActionsPanel.HorizontalAlignment = stackToolbar ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ToolbarActionsPanel.Margin = stackToolbar ? new Thickness(0, 8, 0, 0) : new Thickness(0);

        CompareSummaryGrid.Columns = width < 860 ? 2 : 4;

        bool stackColumns = width < 840;
        ApplySplitLayout(
            stackColumns,
            BottomLeftColumn, BottomSplitterColumn, BottomRightColumn,
            BottomRowSpacer, BottomSplitter, BottomLeftStack, BottomRightCard,
            leftWeight: 1.15, rightWeight: 1.0);
        ApplySplitLayout(
            stackColumns,
            BaselinesLeftColumn, BaselinesSplitterColumn, BaselinesRightColumn,
            BaselinesRowSpacer, BaselinesSplitter, BaselinesLeftCard, BaselinesRightCard,
            leftWeight: 1.0, rightWeight: 1.2);
    }

    private static void ApplySplitLayout(
        bool stack,
        ColumnDefinition leftCol,
        ColumnDefinition splitterCol,
        ColumnDefinition rightCol,
        RowDefinition rowSpacer,
        GridSplitter splitter,
        FrameworkElement leftElement,
        FrameworkElement rightElement,
        double leftWeight,
        double rightWeight)
    {
        if (stack)
        {
            leftCol.Width = new GridLength(1, GridUnitType.Star);
            splitterCol.Width = new GridLength(0);
            rightCol.Width = new GridLength(0);
            rowSpacer.Height = new GridLength(14);
            splitter.Visibility = Visibility.Collapsed;

            Grid.SetRow(leftElement, 0);
            Grid.SetColumn(leftElement, 0);
            Grid.SetColumnSpan(leftElement, 3);

            Grid.SetRow(rightElement, 2);
            Grid.SetColumn(rightElement, 0);
            Grid.SetColumnSpan(rightElement, 3);
        }
        else
        {
            leftCol.Width = new GridLength(leftWeight, GridUnitType.Star);
            splitterCol.Width = new GridLength(16);
            rightCol.Width = new GridLength(rightWeight, GridUnitType.Star);
            rowSpacer.Height = new GridLength(0);
            splitter.Visibility = Visibility.Visible;

            Grid.SetRow(leftElement, 0);
            Grid.SetColumn(leftElement, 0);
            Grid.SetColumnSpan(leftElement, 1);

            Grid.SetRow(rightElement, 0);
            Grid.SetColumn(rightElement, 2);
            Grid.SetColumnSpan(rightElement, 1);
        }
    }
}
