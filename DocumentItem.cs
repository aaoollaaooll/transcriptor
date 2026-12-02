using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Transcriptor.Services;

namespace Transcriptor;

/// <summary>
/// Waiting: en la fila. Working: leyendo. Done: terminado.
/// Stopped: la persona detuvo la lectura (puede tener algunas páginas). Failed: no se pudo leer.
/// </summary>
public enum DocState { Waiting, Working, Done, Stopped, Failed }

/// <summary>Un documento de la lista de la izquierda.</summary>
public sealed class DocumentItem : INotifyPropertyChanged
{
    public DocumentItem(DocumentSource source, string? id = null)
    {
        Source = source;
        Id = id ?? System.Guid.NewGuid().ToString("N");
    }

    /// <summary>Identificador para el guardado automático (nombre del archivo de la sesión).</summary>
    public string Id { get; }
    public DocumentSource Source { get; }
    public string DisplayName => Source.Name;
    public string ToolTipText => Source.FilePath ?? "Imagen pegada desde el portapapeles";

    public List<PageText> Pages { get; } = new();
    public int TotalPages { get; set; }
    public string? EditedText { get; set; }
    public CancellationTokenSource? Cts { get; set; }
    public bool StopRequested { get; set; }
    /// <summary>Contraseña del PDF, solo en memoria mientras el programa está abierto (nunca se guarda).</summary>
    public string? Password { get; set; }
    /// <summary>El PDF pidió contraseña al abrirlo (se recuerda eso, no la contraseña).</summary>
    public bool NeedsPassword { get; set; }
    /// <summary>Tamaño y fecha del archivo cuando se leyó, para saber si después cambió.</summary>
    public string? FileStamp { get; set; }
    /// <summary>Página que se está mostrando en el panel del original.</summary>
    public int ViewPage { get; set; } = 1;
    public string? ErrorMessage { get; set; }
    public string? ErrorDetails { get; set; }

    public bool UsedOcr => Pages.Any(p => p.FromOcr);
    public bool HasText => Pages.Count > 0;
    public bool IsFinished => State is DocState.Done or DocState.Stopped;
    public int KnownPages => TotalPages > 0 ? TotalPages : Pages.Count;

    public string TypeLabel =>
        Source.IsPdf ? "PDF"
        : Source.Bytes != null ? "Imagen pegada"
        : "Imagen";

    /// <summary>Ícono del tipo de documento para la barra contraída.</summary>
    public string TypeGlyph => Source.IsPdf ? "" : "";

    public string PagesLabel => KnownPages > 1 ? $"{KnownPages} páginas" : KnownPages == 1 ? "1 página" : "";

    DocState _state = DocState.Waiting;
    public DocState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            Notify();
            Notify(nameof(StateGlyph));
            Notify(nameof(StateBrush));
            Notify(nameof(StatusBrush));
            Notify(nameof(ProgressVisibility));
        }
    }

    string _statusText = "En espera";
    public string StatusText
    {
        get => _statusText;
        set { if (_statusText != value) { _statusText = value; Notify(); Notify(nameof(CompactToolTip)); } }
    }

    /// <summary>Lo que aparece al pasar el ratón cuando la barra lateral está contraída.</summary>
    public string CompactToolTip => (Position > 0 ? $"{Position}. " : "") + DisplayName + System.Environment.NewLine + StatusText;

    int _position;
    bool _showPosition;

    /// <summary>Lugar en la lista (1, 2, 3…): es el orden en que se juntan en «Todos juntos».</summary>
    public int Position => _position;

    /// <summary>«2. » antes del nombre cuando hay varios documentos.</summary>
    public string PositionLabel => _showPosition ? $"{_position}. " : "";

    public void SetPosition(int position, bool show)
    {
        if (_position == position && _showPosition == show) return;
        _position = position;
        _showPosition = show;
        Notify(nameof(Position));
        Notify(nameof(PositionLabel));
        Notify(nameof(CompactToolTip));
    }

    double _progress;
    public double Progress
    {
        get => _progress;
        set { if (_progress != value) { _progress = value; Notify(); } }
    }

    /// <summary>Ícono de estado (además del texto, para no depender solo del color).</summary>
    public string StateGlyph => State switch
    {
        DocState.Waiting => "",  // reloj
        DocState.Working => "",  // leyendo
        DocState.Done => "",     // palomita
        DocState.Stopped => "",  // pausa
        _ => "",                 // error
    };

    public Brush StateBrush => Res(State switch
    {
        DocState.Done => "OkBrush",
        DocState.Working => "AccentBrush",
        DocState.Stopped => "WarnBrush",
        DocState.Failed => "ErrBrush",
        _ => "MutedBrush",
    });

    public Brush StatusBrush => Res(State switch
    {
        DocState.Failed => "ErrBrush",
        DocState.Stopped => "WarnBrush",
        _ => "MutedBrush",
    });

    public Visibility ProgressVisibility => State == DocState.Working ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Texto corto de estado para la lista.</summary>
    public void RefreshStatus()
    {
        string pages = PagesLabel.Length > 0 ? $"{TypeLabel}, {PagesLabel}" : TypeLabel;
        StatusText = State switch
        {
            DocState.Waiting => "En espera",
            DocState.Working => KnownPages > 1 ? $"Leyendo página {System.Math.Min(Pages.Count + 1, KnownPages)} de {KnownPages}…" : "Leyendo…",
            DocState.Done => $"Listo · {pages}",
            DocState.Stopped => Pages.Count == 0 ? "Detenido · sin leer" : $"Detenido · {Pages.Count} de {KnownPages} páginas",
            _ => "No se pudo leer",
        };
    }

    public void Reset()
    {
        Cts?.Cancel();
        Pages.Clear();
        TotalPages = 0;
        EditedText = null;
        ErrorMessage = null;
        ErrorDetails = null;
        StopRequested = false;
        ViewPage = 1;
        Progress = 0;
        State = DocState.Waiting;
        RefreshStatus();
    }

    static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    public event PropertyChangedEventHandler? PropertyChanged;
    void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
