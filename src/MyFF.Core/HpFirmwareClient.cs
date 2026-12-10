using System.Management;

namespace MyFF.Core;

public sealed record FirmwareSetting(
    string Name,
    string? CurrentValue,
    string[] PossibleValues,
    string Path,
    bool IsReadOnly,
    bool RequiresPhysicalPresence);

/// <summary>
/// The named-settings half of the firmware surface (<c>root\HP\InstrumentedBIOS</c>).
/// Also needs an administrator token. Notes: docs/firmware-settings.md.
/// </summary>
public sealed class HpFirmwareClient : IDisposable
{
    private const string ScopePath = @"root\HP\InstrumentedBIOS";

    private readonly ManagementScope _scope;

    private HpFirmwareClient(ManagementScope scope) => _scope = scope;

    /// <summary>Returns null when the namespace is unreadable (typically: not elevated).</summary>
    public static HpFirmwareClient? TryCreate()
    {
        try
        {
            var scope = new ManagementScope($@"\\.\{ScopePath}");
            scope.Connect();

            var client = new HpFirmwareClient(scope);
            if (client.Enumerate().Count == 0)
            {
                client.Dispose();
                return null;
            }

            return client;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public IReadOnlyList<FirmwareSetting> Enumerate()
    {
        var list = new List<FirmwareSetting>();
        ManagementObjectCollection results;
        try
        {
            using var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM HP_BIOSSetting"));
            results = searcher.Get();
        }
        catch (ManagementException)
        {
            return list;
        }

        foreach (ManagementObject obj in results)
        {
            using (obj)
            {
                var name = obj["Name"] as string;
                if (string.IsNullOrEmpty(name))
                    continue;

                list.Add(new FirmwareSetting(
                    Name: name,
                    CurrentValue: GetString(obj, "CurrentValue"),
                    PossibleValues: (GetString(obj, "PossibleValues") ?? string.Empty)
                        .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    Path: GetString(obj, "Path") ?? string.Empty,
                    IsReadOnly: GetBool(obj, "IsReadOnly"),
                    RequiresPhysicalPresence: GetBool(obj, "RequiresPhysicalPresence")));
            }
        }

        return list;
    }

    public FirmwareResult<bool> Set(string name, string value, string? password = null)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM HP_BIOSSettingInterface"));
            var iface = searcher.Get().Cast<ManagementObject>().FirstOrDefault();
            if (iface is null)
                return FirmwareResult<bool>.Failure(uint.MaxValue, "HP_BIOSSettingInterface not present");

            using (iface)
            {
                // Typed parameters, same reason as the command channel: the object[] overload
                // drops the [out] Return value.
                using var inParams = iface.GetMethodParameters("SetBIOSSetting");
                inParams["Name"] = name;
                // The BIOS expects credentials with an encoding marker; an empty string is not "no password".
                inParams["Password"] = string.IsNullOrEmpty(password) ? string.Empty : "<utf-16/>" + password;
                inParams["Value"] = value;
                using var outParams = iface.InvokeMethod("SetBIOSSetting", inParams, null);

                var rc = outParams is null ? uint.MaxValue : Convert.ToUInt32(outParams["Return"]);
                return rc == 0
                    ? FirmwareResult<bool>.Success(true)
                    : FirmwareResult<bool>.Failure(rc);
            }
        }
        catch (Exception ex)
        {
            return FirmwareResult<bool>.Failure(uint.MaxValue, ex.Message);
        }
    }

    private static string? GetString(ManagementBaseObject obj, string property)
    {
        try
        {
            var value = obj.Properties[property]?.Value;
            return value as string;
        }
        catch (ManagementException)
        {
            return null;
        }
    }

    private static bool GetBool(ManagementBaseObject obj, string property)
    {
        try
        {
            return Convert.ToBoolean(obj.Properties[property]?.Value ?? false);
        }
        catch (ManagementException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        // ManagementScope holds no native handle of its own; the objects created from it are disposed above.
    }
}
