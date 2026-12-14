// SPDX-License-Identifier: MPL-2.0
using System.Windows;

namespace PCL;

public partial class ClassicApplicationResources : ResourceDictionary
{
    public ClassicApplicationResources() => InitializeComponent();

    private void MyIconButton_Click(object sender, EventArgs e) => Application.DeleteSavedAccount(sender);
}
