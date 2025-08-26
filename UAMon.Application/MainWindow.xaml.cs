using System.Windows;
using UAMon.Application.ViewModels;

namespace UAMon.Application
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            DataContext = new MainViewModel() { TreeView = nodeTreeView };
        }
    }
}