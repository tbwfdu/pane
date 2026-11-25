using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowSill.App.ViewModels;

namespace WindowSill.App.Views;

public sealed partial class ConnectView : UserControl
{
    MainViewModel? viewModel;

    public MainViewModel ViewModel
    {
        get => viewModel!;
        set { viewModel = value; Bindings.Update(); }
    }

    public ConnectView() => InitializeComponent();

    void OnTileClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MacTileViewModel tile) ViewModel.ConnectCommand.Execute(tile);
    }

    void OnForget(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is MacTileViewModel tile) ViewModel.ForgetCommand.Execute(tile);
    }
}
