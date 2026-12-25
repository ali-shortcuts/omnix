// Test-only stub so pure-logic harness can compile IHostAdapter (which
// references Microsoft.Office.Core.IRibbonUI) on Linux. Never shipped;
// real Office interop is proven on Windows. Members mirror the real
// IRibbonUI surface OMNIX touches through the interface only.
namespace Microsoft.Office.Core
{
    public interface IRibbonUI
    {
        void Invalidate();
        void InvalidateControl(string controlId);
        void InvalidateControlMso(string controlId);
        void ActivateTab(string controlId);
        void ActivateTabMso(string controlId);
        void ActivateTabQ(string controlId, string namespaceUri);
    }
}

// Test-only WPF MessageBox stub (Linux harness); never shipped.
namespace System.Windows
{
    public enum MessageBoxButton { OK, OKCancel, YesNoCancel, YesNo }
    public enum MessageBoxImage { None, Error, Question, Warning, Information }
    public enum MessageBoxResult { None, OK, Cancel, Yes, No }
    [System.Flags]
    public enum MessageBoxOptions { None = 0, RightAlign = 1, RtlReading = 2 }
    public class ResourceDictionary : System.Collections.Generic.Dictionary<object, object> { public bool Contains(object key) { return ContainsKey(key); } }
    public static class MessageBox
    {
        public static MessageBoxResult Show(string text, string caption,
            MessageBoxButton button, MessageBoxImage image,
            MessageBoxResult defaultResult, MessageBoxOptions options)
        { return defaultResult; }
    }
}

// Test-only DPAPI stub (Linux harness): identity transform so pure-logic
// paths compile/run; real DPAPI is Windows-only and proven there.
// Tests must never assert protection strength from this stub.
namespace System.Security.Cryptography
{
    public enum DataProtectionScope { CurrentUser, LocalMachine }
    public static class ProtectedData
    {
        public static byte[] Protect(byte[] userData, byte[] optionalEntropy, DataProtectionScope scope)
        { return userData == null ? null : (byte[])userData.Clone(); }
        public static byte[] Unprotect(byte[] encryptedData, byte[] optionalEntropy, DataProtectionScope scope)
        { return encryptedData == null ? null : (byte[])encryptedData.Clone(); }
    }
}


// Test-only WPF imaging stub (Linux harness); never shipped.
namespace System.Windows.Media.Imaging
{
    [System.Flags]
    public enum BitmapCreateOptions { None = 0, PreservePixelFormat = 1, DelayCreation = 2 }
    public enum BitmapCacheOption { Default, OnLoad, OnDemand, None }
    public class BitmapFrame
    {
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }
        public static BitmapFrame Create(BitmapFrame source) { return source; }
    }
    public class BitmapDecoder
    {
        public System.Collections.Generic.List<BitmapFrame> Frames { get; private set; }
        public static BitmapDecoder Create(System.IO.Stream stream, BitmapCreateOptions options, BitmapCacheOption cache)
        { throw new System.IO.InvalidDataException("WPF imaging unavailable in Linux test harness."); }
    }
    public class PngBitmapEncoder
    {
        public System.Collections.Generic.List<BitmapFrame> Frames { get; private set; }
        public PngBitmapEncoder() { Frames = new System.Collections.Generic.List<BitmapFrame>(); }
        public void Save(System.IO.Stream stream) { }
    }
}
