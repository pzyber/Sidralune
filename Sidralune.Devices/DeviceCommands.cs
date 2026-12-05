using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Sidralune.Devices
{
    /// <summary>
    /// Commands from the window to a device, sent in the background one after another in the order given, so a slow
    /// driver never holds up the window and a button let go never overtakes its press. A stop drops the commands still
    /// waiting for that device and goes next.
    /// </summary>
    public static class DeviceCommands
    {
        private sealed class Line
        {
            public readonly LinkedList<Tuple<Action, Action<Exception>>> Waiting = new LinkedList<Tuple<Action, Action<Exception>>>();
        }

        // the devices with commands waiting or running, by the device object itself
        private static readonly Dictionary<object, Line> Lines = new Dictionary<object, Line>();

        /// <summary>Sends the command after those sent to the device before; failed (on the sending thread) when it throws.</summary>
        public static void Send(object device, Action command, Action<Exception> failed = null) => Add(device, command, failed, false);

        /// <summary>A stop: the commands still waiting for the device are dropped, and this one goes next.</summary>
        public static void Stop(object device, Action command, Action<Exception> failed = null) => Add(device, command, failed, true);

        private static void Add(object device, Action command, Action<Exception> failed, bool stop)
        {
            if (device == null) throw new ArgumentNullException(nameof(device));
            bool start;
            lock (Lines)
            {
                Line line;
                start = !Lines.TryGetValue(device, out line);
                if (start) Lines[device] = line = new Line();
                if (stop) line.Waiting.Clear();
                line.Waiting.AddLast(Tuple.Create(command, failed));
            }
            // a thread of its own: a driver that takes seconds does not hold up the thread pool's other work
            if (start) Task.Factory.StartNew(() => Drain(device), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private static void Drain(object device)
        {
            while (true)
            {
                Tuple<Action, Action<Exception>> next;
                lock (Lines)
                {
                    var line = Lines[device];
                    if (line.Waiting.Count == 0) { Lines.Remove(device); return; }
                    next = line.Waiting.First.Value;
                    line.Waiting.RemoveFirst();
                }
                try { next.Item1(); }
                catch (Exception ex)
                {
                    try { next.Item2?.Invoke(ex); } catch (Exception) { }
                }
            }
        }
    }
}
