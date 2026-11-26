using System.Management;
using LibreHardwareMonitor.Hardware;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Telemetry;

/// <summary>
/// Best-effort hardware thermal monitoring using LibreHardwareMonitorLib with WMI ACPI fallback.
/// Returns a clear unsupported diagnostic instead of fabricated values when kernel sensors are blocked.
/// </summary>
public sealed class WindowsThermalSensorService : IThermalSensorService
{
    public Task<ThermalSnapshot> ReadTemperaturesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var readings = new List<ThermalReading>();

        try
        {
            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true
            };
            computer.Open();
            try
            {
                foreach (IHardware hw in computer.Hardware)
                {
                    hw.Update();
                    string cat = hw.HardwareType == HardwareType.Cpu ? "CPU" : "GPU";
                    foreach (ISensor sensor in hw.Sensors)
                    {
                        if (sensor.SensorType == SensorType.Temperature &&
                            sensor.Value is float val &&
                            IsPlausibleCelsius(val))
                        {
                            readings.Add(new ThermalReading($"{hw.Name} · {sensor.Name}", cat, Math.Round(val, 1)));
                        }
                    }

                    foreach (IHardware sub in hw.SubHardware)
                    {
                        sub.Update();
                        foreach (ISensor sensor in sub.Sensors)
                        {
                            if (sensor.SensorType == SensorType.Temperature &&
                                sensor.Value is float val &&
                                IsPlausibleCelsius(val))
                            {
                                readings.Add(new ThermalReading($"{sub.Name} · {sensor.Name}", cat, Math.Round(val, 1)));
                            }
                        }
                    }
                }
            }
            finally
            {
                computer.Close();
            }
        }
        catch
        {
            // LibreHardwareMonitorLib may fail without elevation or under HVCI; try WMI ACPI fallback below.
        }

        if (readings.Count == 0)
        {
            TryReadWmiAcpiZones(readings);
        }

        if (readings.Count == 0)
        {
            return Task.FromResult(new ThermalSnapshot(
                IsSupported: false,
                DiagnosticMessage: "Hardware temperature sensors are unavailable on this device without administrator privileges or compatible motherboard ACPI/driver support.",
                Readings: Array.Empty<ThermalReading>()));
        }

        return Task.FromResult(new ThermalSnapshot(
            IsSupported: true,
            DiagnosticMessage: null,
            Readings: readings));
    }

    public static double KelvinTenthsToCelsius(double kelvinTenths)
        => Math.Round((kelvinTenths / 10.0) - 273.15, 1);

    public static bool IsPlausibleCelsius(double celsius)
        => celsius >= 5.0 && celsius <= 130.0;

    private static void TryReadWmiAcpiZones(List<ThermalReading> readings)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            foreach (ManagementBaseObject obj in searcher.Get())
            {
                if (obj["CurrentTemperature"] is null)
                    continue;

                double raw = Convert.ToDouble(obj["CurrentTemperature"]);
                double celsius = KelvinTenthsToCelsius(raw);
                if (IsPlausibleCelsius(celsius))
                {
                    string name = obj["InstanceName"]?.ToString() ?? "ACPI Thermal Zone";
                    readings.Add(new ThermalReading(name, "System", celsius));
                }
            }
        }
        catch
        {
            // WMI MSAcpi_ThermalZoneTemperature requires admin or OEM ACPI support.
        }
    }
}

