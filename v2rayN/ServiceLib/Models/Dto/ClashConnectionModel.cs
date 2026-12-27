using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ServiceLib.Models.Dto;

public class ClashConnectionModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private string? _host;
    private ulong _upload;
    private ulong _download;
    private string? _uploadTraffic;
    private string? _downloadTraffic;
    private string? _uploadSpeed;
    private string? _downloadSpeed;
    private double _time;
    private string? _elapsed;
    private string? _elapsedText;
    private string? _rule;
    private string? _ruleHint;
    private string? _chains;
    private string? _process;
    private string? _processPath;
    private string? _processDetail;
    private bool _isClosed;

    public string? Id { get; set; }
    public string? Network { get; set; }
    public string? Type { get; set; }
    public string? Host { get => _host; set => SetField(ref _host, value); }
    public ulong Upload { get => _upload; set => SetField(ref _upload, value); }
    public ulong Download { get => _download; set => SetField(ref _download, value); }
    public string? UploadTraffic { get => _uploadTraffic; set => SetField(ref _uploadTraffic, value); }
    public string? DownloadTraffic { get => _downloadTraffic; set => SetField(ref _downloadTraffic, value); }
    public string? UploadSpeed { get => _uploadSpeed; set => SetField(ref _uploadSpeed, value); }
    public string? DownloadSpeed { get => _downloadSpeed; set => SetField(ref _downloadSpeed, value); }
    public double Time { get => _time; set => SetField(ref _time, value); }
    public string? Elapsed { get => _elapsed; set => SetField(ref _elapsed, value); }
    public string? ElapsedText { get => _elapsedText; set => SetField(ref _elapsedText, value); }
    public string? Rule { get => _rule; set => SetField(ref _rule, value); }
    public string? RuleHint { get => _ruleHint; set => SetField(ref _ruleHint, value); }
    public string? Chains { get => _chains; set => SetField(ref _chains, value); }
    public string? Process { get => _process; set => SetField(ref _process, value); }
    public string? ProcessPath { get => _processPath; set => SetField(ref _processPath, value); }
    public string? ProcessDetail { get => _processDetail; set => SetField(ref _processDetail, value); }
    public string? Source { get; set; }
    public string? Destination { get; set; }
    public string? DestinationPort { get; set; }
    public bool IsClosed { get => _isClosed; set => SetField(ref _isClosed, value); }
    public DateTimeOffset? ClosedAtUtc { get; set; }

    public void UpdateFrom(ClashConnectionModel source)
    {
        Network = source.Network;
        Type = source.Type;
        Host = source.Host;
        Upload = source.Upload;
        Download = source.Download;
        UploadTraffic = source.UploadTraffic;
        DownloadTraffic = source.DownloadTraffic;
        UploadSpeed = source.UploadSpeed;
        DownloadSpeed = source.DownloadSpeed;
        Time = source.Time;
        Elapsed = source.Elapsed;
        ElapsedText = source.ElapsedText;
        Rule = source.Rule;
        RuleHint = source.RuleHint;
        Chains = source.Chains;
        Process = source.Process;
        ProcessPath = source.ProcessPath;
        ProcessDetail = source.ProcessDetail;
        Source = source.Source;
        Destination = source.Destination;
        DestinationPort = source.DestinationPort;
        IsClosed = source.IsClosed;
        ClosedAtUtc = null;
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
