using L_Mechrevo.WpfP0.Resources;
using MechrevoLite.Hardware;

namespace L_Mechrevo.WpfP0.Services;

internal sealed class PeripheralsService
{
    private readonly PeripheralBatteryReader _reader = new();

    internal async Task<IReadOnlyList<PeripheralBatteryInfo>> GetAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PeripheralBatterySample> samples = await _reader.GetAsync(cancellationToken).ConfigureAwait(false);
        var items = new Dictionary<string, PeripheralBatteryInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (PeripheralBatterySample sample in samples)
        {
            bool bluetooth = sample.Source == PeripheralBatterySource.Bluetooth;
            string name = sample.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = bluetooth ? WpfStrings.PeripheralBluetoothDevice : string.Format(
                    WpfStrings.PeripheralHidDeviceFormat, sample.VendorId.ToString("X4"), sample.ProductId.ToString("X4"));
            }
            if (!string.IsNullOrWhiteSpace(name) && sample.Percent >= 0)
            {
                items.TryAdd(name.Trim(), new PeripheralBatteryInfo(name.Trim(),
                    bluetooth ? WpfStrings.PeripheralSourceBluetooth : "HID", sample.Percent));
            }
        }

        return items.Values
            .OrderBy(item => string.Equals(item.Source, WpfStrings.PeripheralSourceBluetooth, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(item => item.Name, StringComparer.CurrentCulture)
            .Take(6)
            .ToArray();
    }
}
