namespace ASFuelControl.NuovoPignone
{
    internal static class VolumeTotalizerReply
    {
        public static bool TryApply(Common.Nozzle nozzle, byte[] request, byte[] response, bool allowZeroPadding)
        {
            const int blockSize = 12;
            if (response.Length < 2 || response[0] != request[1] || response[1] != request[2])
                return false;

            int payloadLength = response.Length - 2;
            int offset = 2;
            if (request[2] == 0x2D)
            {
                int blocks = payloadLength / blockSize;
                if (payloadLength % blockSize != 0 || blocks < nozzle.ParentFuelPoint.NozzleCount || blocks > 6 ||
                    nozzle.Index < 1 || nozzle.Index > blocks)
                    return false;
                offset += (nozzle.Index - 1) * blockSize;
            }
            else if (request[2] != 0x87 || payloadLength != blockSize)
                return false;

            decimal total = 0;
            for (int i = offset; i < offset + blockSize; i += 2)
            {
                int packedDigits = response[i];
                if (packedDigits + response[i + 1] != 255)
                    return false;
                if (allowZeroPadding && (packedDigits == 0xF0 || packedDigits == 0x0F))
                    packedDigits = 0;
                int tens = packedDigits >> 4;
                int units = packedDigits & 15;
                if (tens > 9 || units > 9)
                    return false;
                total = total * 100 + tens * 10 + units;
            }
            nozzle.TotalVolume = total;
            return true;
        }
    }
}
