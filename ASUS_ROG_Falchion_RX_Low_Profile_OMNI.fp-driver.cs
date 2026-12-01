// FerrisPulse 2.4.3 | C# 5 | ASUS ROG Falchion RX Low Profile via OMNI
// Read protocol: G-Helper (5e20ce4), AsusKeyboard.cs and Models/Falchion.cs;
// FerrisPulse AsusDeviceHelper.cs (OMNI pair list); verified on 0B05:1ACE / 1B06.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using RazerBatteryTray;

namespace FerrisPulse.Extensions
{
    public sealed class FalchionOmniBatteryDriver : HardwareDriverBase
    {
        private const string Name = "ROG Falchion RX Low Profile";
        private const int Vid = 0x0B05, Pid = 0x1ACE, KeyboardPid = 0x1B06;
        private const int ReportSize = 64;
        private static readonly object QueryLock = new object();

        public override string DriverId { get { return "external.asus.falchion_rx_lp.omni.battery"; } }
        public override string Brand { get { return "ASUS"; } }
        public override bool IsExternalPackage { get { return true; } }
        public override int Priority { get { return 300; } }

        // OMNI can serve a different keyboard and a mouse. Claim only our child row.
        public override bool MatchesVidPid(int vid, int pid) { return false; }
        public override bool CanHandle(MouseBatteryInfo dev)
        {
            return dev != null && dev.DriverId == DriverId;
        }

        public override void PopulateCapabilities(MouseBatteryInfo dev)
        {
            if (!CanHandle(dev)) return;
            dev.Capabilities = new DeviceCapabilities {
                SupportsBattery = true, SupportsDpi = false, SupportsDpiStages = false,
                SupportsPollingRate = false, SupportsXyIndependence = false,
                SupportsHardwareDpiMonitor = false, SupportsFastDpiMonitor = false,
                MinDpi = 0, MaxDpi = 0, DpiStep = 0, SensorDescription = "",
                SupportedPollingRates = new int[0]
            };
            dev.SupportsDpiWrite = false;
            dev.SupportsPollingRateWrite = false;
        }

        // Compare the instance root of two collections on the same USB interface.
        // The final "&NNNN" in the Windows instance component identifies the collection.
        private static string ReceiverKey(HidDeviceDescriptor ep, int page, string collection)
        {
            if (ep == null || ep.VendorId != Vid || ep.ProductId != Pid ||
                ep.UsagePage != page || ep.Usage != 1 || ep.InputReportLength != ReportSize ||
                ep.OutputReportLength != ReportSize || ep.FeatureReportLength != 0 ||
                string.IsNullOrEmpty(ep.DevicePath)) return null;
            string[] parts = ep.DevicePath.Split('#');
            if (parts.Length != 4 ||
                !string.Equals(parts[0], @"\\?\hid", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(parts[1], "vid_0b05&pid_1ace&mi_02&" + collection,
                    StringComparison.OrdinalIgnoreCase)) return null;
            int suffix = parts[2].LastIndexOf('&');
            if (suffix <= 0 || parts[2].Length - suffix != 5) return null;
            return parts[2].Substring(0, suffix).ToUpperInvariant();
        }

        private void Trace(string message)
        {
            HardwareDiagnosticService.RecordDriverTrace(DriverId, "0B05:1ACE", message);
        }

        // Exactly two query frames are allowed. Both use vendor interrupt OUT/IN.
        // Standard keyboard input collections and feature reports are never opened.
        private byte[] ReadStatus(HidDeviceDescriptor ep, bool pairList)
        {
            byte[] tx = new byte[ReportSize];
            tx[0] = pairList ? (byte)1 : (byte)2;
            tx[1] = pairList ? (byte)0xA0 : (byte)0x12;
            tx[2] = pairList ? (byte)0 : (byte)1;
            string operation = pairList ? "配对表" : "键盘电量";
            IntPtr handle = HidTransport.Open(ep.DevicePath);
            if (!HidTransport.IsValidHandle(handle)) { Trace(operation + "端点打开失败"); return null; }
            try
            {
                if (!HidTransport.WriteReport(handle, tx, ReportSize, 300))
                {
                    Trace(operation + "查询发送失败");
                    return null;
                }
                Stopwatch timer = Stopwatch.StartNew();
                for (int i = 0; i < 4; i++)
                {
                    int remaining = 800 - (int)timer.ElapsedMilliseconds;
                    byte[] rx;
                    if (remaining <= 0 || !HidTransport.ReadReportExact(handle, ReportSize, remaining, out rx)) break;
                    if (rx == null || rx.Length != ReportSize || rx[0] != tx[0]) continue;
                    if (rx[1] == 0xFF && rx[2] == 0xAA) break;
                    if (rx[1] == tx[1] && rx[2] == tx[2]) return rx;
                }
                Trace(operation + "未收到有效应答");
                return null;
            }
            finally { HidTransport.Close(handle); }
        }

        private static bool ContainsFalchion(byte[] rx)
        {
            if (rx == null || rx.Length != ReportSize || rx[0] != 1 ||
                rx[1] != 0xA0 || rx[2] != 0 || rx[3] != 1) return false;
            for (int i = 5; i + 3 < rx.Length; i += 4)
            {
                int pairedPid = rx[i] | (rx[i + 1] << 8);
                if (pairedPid == 0) break;
                if (pairedPid == KeyboardPid) return true;
            }
            return false;
        }

        private static bool HasBatterySample(byte[] rx)
        {
            return rx != null && rx.Length == ReportSize && rx[0] == 2 &&
                rx[1] == 0x12 && rx[2] == 1 && rx[11] <= 100 &&
                (rx[11] > 0 || rx[9] == 1);
        }

        private MouseBatteryInfo ReadKeyboard(HidDeviceDescriptor keyboard, string key)
        {
            string id = DriverId + "|" + key + "|1B06";
            MouseBatteryInfo info = new MouseBatteryInfo {
                DriverId = DriverId, DeviceId = id, HardwareFingerprint = id,
                HardwareId = keyboard.DevicePath, DeviceName = Name, Brand = Brand,
                Category = DeviceCategory.Keyboard, Transport = "2.4 GHz (ROG OMNI)",
                IsDonglePresent = true, IsChargingUnknown = true, BatteryPercent = -1,
                LastUpdated = DateTime.MinValue
            };
            byte[] rx = ReadStatus(keyboard, false);
            if (HasBatterySample(rx))
            {
                info.BatteryPercent = rx[11];
                info.IsCharging = rx[9] == 1;
                info.IsChargingUnknown = rx[9] > 1;
                info.IsConnected = true;
                info.LastUpdated = DateTime.Now;
                if (!info.IsChargingUnknown)
                    DriverStateStore.SaveBatteryState(id, info.BatteryPercent, info.IsCharging, Name);
            }
            else
            {
                if (rx != null) Trace("电量应答为空闲值或百分比越界");
                int cached;
                bool oldCharging;
                string oldName;
                DateTime observed;
                bool known = DriverStateStore.TryLoadBatteryState(id, out cached, out oldCharging, out oldName, out observed);
                if (known && cached >= 0 && cached <= 100)
                {
                    info.BatteryPercent = cached;
                    info.LastUpdated = observed;
                    info.CustomTooltip = "键盘未应答，显示上次读取的电量";
                }
                else info.CustomTooltip = "键盘已配对，等待首次有效电量应答";
                info.IsConnected = false;
                info.IsSleeping = true;
                info.IsCharging = false;
            }
            info.ExactBatteryPercent = info.BatteryPercent;
            PopulateCapabilities(info);
            return info;
        }

        public override List<MouseBatteryInfo> QueryDevices()
        {
            lock (QueryLock)
            {
                List<MouseBatteryInfo> results = new List<MouseBatteryInfo>();
                try
                {
                    List<HidDeviceDescriptor> eps = HidTransport.Enumerate(Vid, Pid);
                    foreach (HidDeviceDescriptor receiver in eps)
                    {
                        string key = ReceiverKey(receiver, 0xFF02, "col01");
                        if (key == null) continue;
                        HidDeviceDescriptor keyboard = eps.Find(delegate(HidDeviceDescriptor ep) {
                            return key == ReceiverKey(ep, 0xFF00, "col02");
                        });
                        if (keyboard == null) { Trace("同一接收器缺少匹配的键盘端点"); continue; }
                        if (ContainsFalchion(ReadStatus(receiver, true)))
                            results.Add(ReadKeyboard(keyboard, key));
                    }
                }
                catch (Exception ex) { Trace("查询异常 " + ex.GetType().Name); }
                return results;
            }
        }
    }
}
