namespace MiscMods;

internal static class Crc32
{
  private static readonly uint[][] Tables = CreateTables();

  private static uint[][] CreateTables()
  {
    var tables = new uint[8][];
    for (var k = 0; k < 8; k++)
    {
      tables[k] = new uint[256];
    }
    for (uint i = 0; i < 256; i++)
    {
      var c = i;
      for (var bit = 0; bit < 8; bit++)
      {
        c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
      }
      tables[0][i] = c;
    }
    for (var i = 0; i < 256; i++)
    {
      for (var k = 1; k < 8; k++)
      {
        tables[k][i] = (tables[k - 1][i] >> 8) ^ tables[0][tables[k - 1][i] & 255];
      }
    }
    return tables;
  }

  // Slicing-by-8: the byte-at-a-time loop is several times slower on large saves.
  internal static uint Compute(byte[] bytes)
  {
    var t = Tables;
    var crc = ~0u;
    var i = 0;
    for (; i + 8 <= bytes.Length; i += 8)
    {
      crc ^= (uint)(bytes[i] | bytes[i + 1] << 8 | bytes[i + 2] << 16 | bytes[i + 3] << 24);
      crc = t[7][crc & 255] ^ t[6][(crc >> 8) & 255] ^ t[5][(crc >> 16) & 255] ^ t[4][crc >> 24]
        ^ t[3][bytes[i + 4]] ^ t[2][bytes[i + 5]] ^ t[1][bytes[i + 6]] ^ t[0][bytes[i + 7]];
    }
    for (; i < bytes.Length; i++)
    {
      crc = t[0][(crc ^ bytes[i]) & 255] ^ (crc >> 8);
    }
    return ~crc;
  }
}
