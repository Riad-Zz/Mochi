using System.Windows;
using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Controls;

public sealed class ProcessItemTemplateSelector : DataTemplateSelector
{
    public DataTemplate? GroupHeaderTemplate { get; set; }
    public DataTemplate? ProcessRowTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
        => item is ProcessGroupHeaderItem ? GroupHeaderTemplate : ProcessRowTemplate;
}

