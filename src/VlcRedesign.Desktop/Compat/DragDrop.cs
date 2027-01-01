using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Windows.Input;

namespace System.Windows
{
    public delegate void DragEventHandler(object sender, DragEventArgs e);

    public static class DataFormats
    {
        public const string FileDrop = "FileDrop", Text = "Text", UnicodeText = "UnicodeText", StringFormat = "Text";
    }

    public interface IDataObject
    {
        bool GetDataPresent(string format);
        bool GetDataPresent(Type type);
        object? GetData(string format);
        object? GetData(Type type);
    }

    /// <summary>What is dragged inside the app: values by format name or by type.</summary>
    public sealed class DataObject : IDataObject
    {
        private readonly Dictionary<object, object> _data = new();
        public DataObject() { }
        public DataObject(Type type, object value) => _data[type] = value;
        public DataObject(string format, object value) => _data[format] = value;
        public void SetData(string format, object value) => _data[format] = value;
        public void SetData(Type type, object value) => _data[type] = value;
        public bool GetDataPresent(string format) => _data.ContainsKey(format);
        public bool GetDataPresent(Type type) => _data.ContainsKey(type);
        public object? GetData(string format) => _data.GetValueOrDefault(format);
        public object? GetData(Type type) => _data.GetValueOrDefault(type);
    }

    /// <summary>What another program drags in: files and text.</summary>
    internal sealed class OuterData(IDataTransfer data) : IDataObject
    {
        public bool GetDataPresent(string format) => format == DataFormats.FileDrop ? data.Contains(DataFormat.File) : data.Contains(DataFormat.Text);
        public bool GetDataPresent(Type type) => false;
        public object? GetData(Type type) => null;
        public object? GetData(string format) => format == DataFormats.FileDrop
            ? data.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray()
            : data.TryGetText();
    }

    public sealed class DragEventArgs(Avalonia.Input.DragEventArgs inner) : EventArgs
    {
        public IDataObject Data { get; } = DragDrop.Current ?? new OuterData(inner.DataTransfer);
        public DragDropEffects Effects { get => inner.DragEffects; set => inner.DragEffects = value; }
        public DragDropEffects AllowedEffects => DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;
        public KeyModifiers KeyStates => inner.KeyModifiers;
        public bool Handled { get => inner.Handled; set => inner.Handled = value; }
        public object? OriginalSource => inner.Source;
        public Point GetPosition(Avalonia.Visual to) => inner.GetPosition(to);
    }

    /// <summary>
    /// Drags that start in the app. They stay in it: the pointer is followed here and the app's own elements get the
    /// drag events, the same on every system.
    /// </summary>
    public static class DragDrop
    {
        internal static IDataObject? Current { get; private set; }

        public static DragDropEffects DoDragDrop(AvaloniaObject source, object data, DragDropEffects allowed)
        {
            if (Current != null || source is not Avalonia.Visual v || Avalonia.Controls.TopLevel.GetTopLevel(v) is not { } top || Mouse.LeftButton != MouseButtonState.Pressed) return DragDropEffects.None;
            Current = data as IDataObject ?? new DataObject(data.GetType(), data);
            var frame = new DispatcherFrame();
            var carried = new DataTransfer();
            Interactive? over = null;
            var effect = DragDropEffects.None;
            var cursor = top.Cursor;
            Point at = default;

            Avalonia.Input.DragEventArgs Raise(RoutedEvent<Avalonia.Input.DragEventArgs> ev, Interactive to, PointerEventArgs? e)
            {
                var local = e?.GetPosition(to) ?? at;
                var args = new Avalonia.Input.DragEventArgs(ev, carried, to, local, e?.KeyModifiers ?? KeyModifiers.None) { DragEffects = allowed };
                to.RaiseEvent(args);
                return args;
            }

            void Move(PointerEventArgs e)
            {
                var hit = top.InputHitTest(e.GetPosition(top)) as Interactive;
                if (hit is not Avalonia.Visual h || !h.GetSelfAndVisualAncestors().OfType<Interactive>().Any(Avalonia.Input.DragDrop.GetAllowDrop)) hit = null;
                if (!ReferenceEquals(hit, over))
                {
                    if (over != null) Raise(Avalonia.Input.DragDrop.DragLeaveEvent, over, e);
                    over = hit;
                    if (over != null) Raise(Avalonia.Input.DragDrop.DragEnterEvent, over, e);
                }
                if (over == null) effect = DragDropEffects.None;
                else
                {
                    var args = Raise(Avalonia.Input.DragDrop.DragOverEvent, over, e);
                    effect = args.Handled ? args.DragEffects & allowed : DragDropEffects.None;
                }
                top.Cursor = effect == DragDropEffects.None ? Cursors.No : Cursors.Hand;
            }

            void OnMove(object? s, PointerEventArgs e) { e.Handled = true; Move(e); }
            void OnUp(object? s, PointerReleasedEventArgs e)
            {
                e.Handled = true;
                Move(e);
                if (over != null && effect != DragDropEffects.None) effect = Raise(Avalonia.Input.DragDrop.DropEvent, over, e).DragEffects & allowed;
                frame.Continue = false;
            }
            void OnKey(object? s, KeyEventArgs e)
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                if (over != null) Raise(Avalonia.Input.DragDrop.DragLeaveEvent, over, null);
                effect = DragDropEffects.None;
                frame.Continue = false;
            }

            Mouse.Capture(top);
            top.AddHandler(InputElement.PointerMovedEvent, OnMove, RoutingStrategies.Tunnel, true);
            top.AddHandler(InputElement.PointerReleasedEvent, OnUp, RoutingStrategies.Tunnel, true);
            top.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel, true);
            try { Dispatcher.UIThread.PushFrame(frame); }
            finally
            {
                top.RemoveHandler(InputElement.PointerMovedEvent, OnMove);
                top.RemoveHandler(InputElement.PointerReleasedEvent, OnUp);
                top.RemoveHandler(InputElement.KeyDownEvent, OnKey);
                top.Cursor = cursor;
                Mouse.Capture(null);
                Current = null;
            }
            return effect;
        }
    }

    /// <summary>The clipboard's text, read and written at once as WPF does.</summary>
    public static class Clipboard
    {
        private static Avalonia.Input.Platform.IClipboard? Board => VlcRedesign.Platform.Lifetime.Main?.Clipboard;
        public static void SetText(string text) { if (Board is { } b) VlcRedesign.Platform.Wait.For(Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(b, text)); }
        public static string GetText() => Board is { } b ? VlcRedesign.Platform.Wait.For(Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(b)) ?? "" : "";
        public static bool ContainsText() => GetText().Length > 0;
        public static bool ContainsFileDropList() => false;
        public static System.Collections.Specialized.StringCollection GetFileDropList() => [];
    }
}
