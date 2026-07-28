using System.Windows;
using NMSL.Client.ViewModels;

namespace NMSL.Client;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new AppViewModel();
    }
}
