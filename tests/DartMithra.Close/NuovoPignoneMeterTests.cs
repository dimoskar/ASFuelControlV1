using System;
using ASFuelControl.Common;
using ASFuelControl.NuovoPignone;

namespace ASFuelControl.DartMithra
{
    internal static class NuovoPignoneMeterTests
    {
        private static void Expect(Nozzle nozzle, byte[] request, byte[] response, bool allowPadding, bool expectedValid, decimal expectedTotal)
        {
            bool valid = VolumeTotalizerReply.TryApply(nozzle, request, response, allowPadding);
            if (valid != expectedValid || nozzle.TotalVolume != expectedTotal)
                throw new Exception("Unexpected Nuovo Pignone meter result for " + BitConverter.ToString(response));
        }

        public static void Run()
        {
            var pump = new FuelPoint { NozzleCount = 2 };
            var nozzle = pump.Nozzles[0];
            nozzle.TotalVolume = 10000;
            byte[] single = { 0, 0x0A, 0x87 };
            byte[] good = { 0x0A, 0x87, 0, 255, 0, 255, 0, 255, 0, 255, 0x25, 0xDA, 0x09, 0xF6 };
            var empty = new byte[0];
            Expect(nozzle, single, empty, true, false, 10000);
            var invalid = (byte[])good.Clone();
            invalid[0]++;
            Expect(nozzle, single, invalid, true, false, 10000);
            invalid[0] = good[0];
            invalid[1] = 0x2D;
            Expect(nozzle, single, invalid, true, false, 10000);
            invalid[1] = good[1];
            invalid[13] = 0;
            Expect(nozzle, single, invalid, true, false, 10000);
            invalid[12] = 0xAA;
            invalid[13] = 0x55;
            Expect(nozzle, single, invalid, true, false, 10000);
            Expect(nozzle, single, good, true, true, 2509);
            good[2] = 0xF0;
            good[3] = 0x0F;
            Expect(nozzle, single, good, true, true, 2509);
            Expect(nozzle, single, good, false, false, 2509);

            byte[] multi = { 0, 0x0A, 0x2D };
            var twoMeters = new byte[26];
            twoMeters[0] = multi[1];
            twoMeters[1] = multi[2];
            for (int i = 3; i < twoMeters.Length; i += 2)
                twoMeters[i] = 255;
            twoMeters[24] = 0x42;
            twoMeters[25] = 0xBD;
            var second = pump.Nozzles[1];
            second.TotalVolume = 8000;
            var truncated = new byte[25];
            Array.Copy(twoMeters, truncated, truncated.Length);
            Expect(second, multi, truncated, false, false, 8000);
            Expect(second, multi, twoMeters, false, true, 42);
            Expect(nozzle, multi, twoMeters, false, true, 0);
        }
    }
}
