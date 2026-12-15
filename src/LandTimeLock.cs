using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SailingEra;

internal sealed partial class RunningGame
{
    // Build 12609440 的移動、紮營及加天數事件都經過 LandData.set_TotalCostDay。
    // 它會先推進世界日曆並廣播跨日，再記錄探險天數。事後改回日期無法撤銷結算。
    private const int LandDaySetter = 0x6219D0;
    private volatile LandTimeLock? landTime;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushInstructionCache(SafeProcessHandle process, nint address, nuint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    internal sealed class LandTimeLock(SafeProcessHandle process, nint entry, Guid session, int days, DateOnly date)
    {
        // 只暫停此探險入口，不動共用的 CalendarMgr 或磁碟上的遊戲檔案。
        private const ulong Original = 0x83485708245C8948;
        private const ulong Locked = (Original & ~0xFFUL) | 0xC3;
        private bool owned;

        private bool Matches(ulong head) =>
            ReadProcessMemory(process, entry, out var first, 8, out var n) && n == 8 && (ulong)first == head &&
            ReadProcessMemory(process, entry + 0x8B, out var advance, 8, out n) && n == 8 &&
            advance == 0x0D8B480047B500E8 &&
            ReadProcessMemory(process, entry + 0xC9, out var store, 8, out n) && n == 8 &&
            (ulong)store == 0x8B48000000C89F89UL;

        private bool Change(ulong head)
        {
            long first = (byte)head;
            if (!WriteProcessMemory(process, entry, in first, 1, out var n) || n != 1) return false;
            if (head == Locked) owned = true;
            return FlushInstructionCache(process, entry, 1) && Matches(head);
        }

        internal bool Hold(Status game, CancellationToken stop)
        {
            if (stop.IsCancellationRequested || game.Session != session || game.Land?.Days != days ||
                game.Data?.Date != date) return false;
            if (owned) return Matches(Locked);
            if (!Matches(Original) || stop.IsCancellationRequested) return false;
            return Change(Locked);
        }

        internal bool Restore()
        {
            // 保留原程序的控制代碼，避免程序編號重用後誤寫另一局。
            if (owned)
            {
                uint state = WaitForSingleObject(process, 0);
                if (state != 0 && (state != 258 || !Matches(Original) &&
                    (!Matches(Locked) || !Change(Original)))) return false;
            }
            owned = false;
            process.Dispose();
            return true;
        }
    }

    internal bool LandTimeHeld => landTime != null;

    internal bool ReleaseLandTime()
    {
        lock (gate)
        {
            if (landTime != null && !landTime.Restore()) return false;
            landTime = null;
            return true;
        }
    }

    // Poll 已在 gate 中核對當局、陣營與地圖。事件同樣要鎖時間，補給仍按原規則暫停。
    private bool HoldLandTime(Status game, Frame frame, nint image, CancellationToken stop)
    {
        if (landTime != null) return landTime.Hold(game, stop);
        if (frame.Land == null || frame.Visit.LandData == 0) return false;
        SafeProcessHandle? handle = null;
        try
        {
            using var process = Process.GetProcessById(game.Id);
            handle = OpenProcess(0x100000 | 0x0010 | 0x0020 | 0x0008, false, game.Id);
            if (handle.IsInvalid || process.StartTime.ToUniversalTime() != game.Started ||
                process.ProcessName != "SailingEra" || process.HasExited ||
                Directory.GetFiles(@"\\.\pipe\", RealtimeRequest.Name).Length != 0 ||
                Snapshot(handle, image) != frame) return false;
            var clock = new LandTimeLock(handle, image + LandDaySetter, game.Session, frame.Land.Days, frame.Data.Date);
            bool success = clock.Hold(game, stop);
            if (!success && clock.Restore()) return false;
            landTime = clock;
            handle = null;
            return success;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or
            IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
        finally { handle?.Dispose(); }
    }
}
