using System.ComponentModel;

namespace Roboflow;

public sealed class TransferItem : INotifyPropertyChanged
{
    public required string Path { get; init; }
    public bool IsDirectory { get; init; }
    private string _transferStatus = "READY";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string TransferStatus
    {
        get => _transferStatus;
        private set
        {
            if (_transferStatus == value)
                return;
            _transferStatus = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TransferStatus)));
        }
    }

    public void SetTransferStatus(string status) => TransferStatus = status;

    public string DisplayName => System.IO.Path.GetFileName(
        System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } name
            ? name
            : Path;

    public string KindLabel => IsDirectory ? "FOLDER" : "FILE";
}
