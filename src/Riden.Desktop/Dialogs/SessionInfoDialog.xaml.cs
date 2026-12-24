using System.Windows;
using System.Windows.Input;

namespace Riden.Desktop.Dialogs;

public partial class SessionInfoDialog : Window
{
    public SessionInfoDialog(string name, string operatorName, string tags, string notes)
    {
        _nameText = name;
        _operatorText = operatorName;
        _tagsText = tags;
        _notesText = notes;
        InitializeComponent();
        DataContext = this;
    }

    public string ResultName { get; private set; } = "";
    public string ResultOperator { get; private set; } = "";
    public string ResultTags { get; private set; } = "";
    public string ResultNotes { get; private set; } = "";

    private string _nameText;
    public string NameText { get => _nameText; set => _nameText = value; }
    private string _operatorText;
    public string OperatorText { get => _operatorText; set => _operatorText = value; }
    private string _tagsText;
    public string TagsText { get => _tagsText; set => _tagsText = value; }
    private string _notesText;
    public string NotesText { get => _notesText; set => _notesText = value; }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        var name = NameText.Trim();
        if (name.Length == 0)
        {
            MessageBox.Show(this, "请填写会话名称。", "输入有误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ResultName = name;
        ResultOperator = OperatorText.Trim();
        ResultTags = TagsText.Trim();
        ResultNotes = NotesText.Trim();
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
