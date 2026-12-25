using System.Windows;
using System.Windows.Controls;

namespace PurchaseApp;

public partial class MenuView : UserControl
{
    // 申請者に下書きがあれば「新規申請」の代わりに「下書きの続き」を示す。
    internal MenuView(bool applicant, bool hasDraft)
    {
        InitializeComponent();
        Mine.Visibility = applicant ? Visibility.Visible : Visibility.Collapsed;
        NewRequest.Visibility = applicant && !hasDraft ? Visibility.Visible : Visibility.Collapsed;
        Draft.Visibility = applicant && hasDraft ? Visibility.Visible : Visibility.Collapsed;
        Inbox.Visibility = applicant ? Visibility.Collapsed : Visibility.Visible;
        History.Visibility = Inbox.Visibility;
    }
}
