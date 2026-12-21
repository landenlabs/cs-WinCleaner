using System.Text;
using Microsoft.Win32;

namespace WinCleaner.Core.Util;

/// <summary>A registry value saved before a change, so it can be put back by double-clicking the .reg file.</summary>
public sealed record RegBackupValue(string KeyPath, string Name, object Value, RegistryValueKind Kind);

/// <summary>Writes .reg files (the format regedit imports).</summary>
public static class RegFile
{
    public static void Write(string path, IEnumerable<RegBackupValue> values)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Windows Registry Editor Version 5.00");
        foreach (var key in values.GroupBy(v => v.KeyPath, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine();
            sb.Append('[').Append(key.Key).AppendLine("]");
            foreach (var v in key)
            {
                sb.Append(v.Name.Length == 0 ? "@" : Quote(v.Name)).Append('=').AppendLine(Encode(v.Value, v.Kind));
            }
        }
        File.WriteAllText(path, sb.ToString(), Encoding.Unicode);
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string Hex(byte[] bytes) => string.Join(",", bytes.Select(b => b.ToString("x2")));

    private static string Encode(object value, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.String => Quote((string)value),
        RegistryValueKind.ExpandString => "hex(2):" + Hex(Encoding.Unicode.GetBytes((string)value + "\0")),
        RegistryValueKind.MultiString => "hex(7):" + Hex(Encoding.Unicode.GetBytes(string.Join("\0", (string[])value) + "\0\0")),
        RegistryValueKind.DWord => "dword:" + unchecked((uint)(int)value).ToString("x8"),
        RegistryValueKind.QWord => "hex(b):" + Hex(BitConverter.GetBytes((long)value)),
        RegistryValueKind.Binary => "hex:" + Hex((byte[])value),
        _ => Quote(value.ToString() ?? ""),
    };

    public static string RootName(RegistryKey root) => root.Name; // e.g. HKEY_CURRENT_USER
}
