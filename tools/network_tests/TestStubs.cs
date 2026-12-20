// SPDX-License-Identifier: BSD-2-Clause
// PacketsTable and StackDataReader need two engine helpers; these tests stub them.
namespace GUO.Utility.Logging
{
    internal static class Log { internal static void Trace(string message) { } }
}

// StackDataReader's string readers; the real helper pulls in SDL. Not exercised by these tests.
namespace GUO.Utility
{
    internal static class StringHelper
    {
        internal static bool IsSafeChar(int c) => c >= 0x20 && c < 0xFFFE;
        internal static string Cp1252ToString(ReadOnlySpan<byte> bytes) => System.Text.Encoding.Latin1.GetString(bytes);
    }
}
