using System;
using System.Windows;

namespace HaCreator.GUI;

public partial class HaEditor
{
    private void ShowUiLayout_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new UiLayout.UiLayoutEditor { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "UI Layout Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
