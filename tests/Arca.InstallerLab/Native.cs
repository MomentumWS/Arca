using System.Runtime.InteropServices;
using System.IO;
using System.Text;

namespace Arca.InstallerLab;

internal static class Native
{
    [DllImport("kernel32.dll")] private static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[]? buffer, uint size);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiEnumRelatedProductsW(string upgrade, uint reserved, uint index, StringBuilder product);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiGetProductInfoW(string product, string property, StringBuilder? value, ref uint size);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnumProductsExW(string product, string? userSid, uint contexts, uint index,
        StringBuilder installed, out uint context, IntPtr sid, IntPtr sidLength);

    internal static uint ProductContext(string product)
    {
        var installed = new StringBuilder(39);
        // MSIINSTALLCONTEXT_ALL covers current-user managed/unmanaged products and machine products.
        var result = MsiEnumProductsExW(product, null, 7, 0, installed, out var context, IntPtr.Zero, IntPtr.Zero);
        if (result == 259) return 0;
        Check(result, "MsiEnumProductsEx");
        if (!product.Equals(installed.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Windows Installer 返回了其他产品。");
        return context;
    }

    internal static bool FirmwareContainsVmware()
    {
        const uint rawSmbios = 0x52534D42;
        var count = GetSystemFirmwareTable(rawSmbios, 0, null, 0);
        if (count == 0 || count > 4 * 1024 * 1024) return false;
        var data = new byte[count];
        return GetSystemFirmwareTable(rawSmbios, 0, data, count) == count && Encoding.ASCII.GetString(data).Contains("VMware", StringComparison.OrdinalIgnoreCase);
    }
    internal static List<string> Related(string upgrade)
    {
        var products = new List<string>();
        for (uint i = 0; ; i++) { var product = new StringBuilder(39); var code = MsiEnumRelatedProductsW(upgrade, 0, i, product); if (code == 259) return products; Check(code, "MsiEnumRelatedProducts"); products.Add(product.ToString()); }
    }
    internal static string? ProductInfo(string product, string property)
    {
        uint length = 0; var result = MsiGetProductInfoW(product, property, null, ref length);
        if (result == 1605) return null;
        if (result != 0 && result != 234) Check(result, "MsiGetProductInfo " + property);
        var buffer = new StringBuilder((int)length + 1); length++;
        Check(MsiGetProductInfoW(product, property, buffer, ref length), "MsiGetProductInfo " + property); return buffer.ToString();
    }
    internal static void Check(uint result, string action) { if (result != 0) throw new IOException(action + " Win32返回码=" + result); }
}

internal sealed class MsiDatabase : IDisposable
{
    private readonly uint database;
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiOpenDatabaseW(string path, IntPtr mode, out uint db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiDatabaseOpenViewW(uint db, string query, out uint view);
    [DllImport("msi.dll")] private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")] private static extern uint MsiViewFetch(uint view, out uint record);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiRecordGetStringW(uint record, uint field, StringBuilder? buffer, ref uint size);
    [DllImport("msi.dll")] private static extern uint MsiRecordReadStream(uint record, uint field, byte[] buffer, ref uint size);
    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(uint handle);
    internal MsiDatabase(string path) { Native.Check(MsiOpenDatabaseW(path, IntPtr.Zero, out database), "只读打开 MSI"); }
    internal List<string[]> Rows(string query, int count)
    {
        Native.Check(MsiDatabaseOpenViewW(database, query, out var view), "读取 MSI 表");
        try
        {
            Native.Check(MsiViewExecute(view, 0), "查询 MSI 表"); var rows = new List<string[]>();
            while (true)
            {
                var status = MsiViewFetch(view, out var record); if (status == 259) return rows; Native.Check(status, "枚举 MSI 表");
                try { var row = new string[count]; for (uint i = 0; i < count; i++) { uint n = 0; MsiRecordGetStringW(record, i + 1, null, ref n); var buffer = new StringBuilder((int)n + 1); n++; Native.Check(MsiRecordGetStringW(record, i + 1, buffer, ref n), "MSI 单元格"); row[i] = buffer.ToString(); } rows.Add(row); }
                finally { MsiCloseHandle(record); }
            }
        }
        finally { MsiCloseHandle(view); }
    }
    internal void Extract(string stream, string path)
    {
        if (stream != "payload.cab") throw new InvalidDataException("意外 MSI 流。");
        Native.Check(MsiDatabaseOpenViewW(database, "SELECT `Data` FROM `_Streams` WHERE `Name`='payload.cab'", out var view), "打开 CAB 流");
        uint record = 0;
        try { Native.Check(MsiViewExecute(view, 0), "查询 CAB"); Native.Check(MsiViewFetch(view, out record), "读取 CAB"); using var file = File.Create(path); var buffer = new byte[65536]; while (true) { uint n = (uint)buffer.Length; Native.Check(MsiRecordReadStream(record, 1, buffer, ref n), "读取 CAB 字节"); if (n == 0) break; file.Write(buffer, 0, (int)n); } }
        finally { if (record != 0) MsiCloseHandle(record); MsiCloseHandle(view); }
    }
    public void Dispose() => MsiCloseHandle(database);
}
