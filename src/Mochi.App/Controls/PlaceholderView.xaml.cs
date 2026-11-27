using System.Windows.Controls;
using MahApps.Metro.IconPacks;

namespace Mochi.App.Controls;

public partial class PlaceholderView : UserControl
{
    public PlaceholderView()
    {
        InitializeComponent();
    }

    public PlaceholderView(string title, string subtitle, PackIconLucideKind iconKind) : this()
    {
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        ModuleIcon.Kind = iconKind;
    }
}

