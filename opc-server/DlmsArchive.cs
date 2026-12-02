using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ModbusOpcServer;

internal sealed partial class DlmsDriver
{
    internal sealed class Archive
    {
        internal string[] Columns { get; }
        internal string[][] Rows { get; }
        internal Archive(string[] columns, string[][] rows) { Columns = columns; Rows = rows; }
    }

    internal Archive ReadArchive(string obis, DateTime from, DateTime until)
    {
        if (from >= until) throw new ArgumentException(UiLanguage.T("Конец периода должен быть позже начала.", "The end of the range must be after the start."));
        var capture = new ArchiveReader(Get(7, 3, obis));
        var columns = new string[capture.Count(1, 128)];
        byte[] clock = null;
        var clockColumn = -1;
        for (var index = 0; index < columns.Length; index++)
        {
            var start = capture.Position;
            capture.Expect(capture.Count(2, 4) == 4);
            var type = capture.Number(18, 2);
            var code = capture.Octets();
            capture.Expect(code.Length == 6);
            var attribute = capture.Number(15, 1);
            var dataIndex = capture.Number(18, 2);
            columns[index] = $"{string.Join(".", code)} · {type}/{attribute}/{dataIndex}";
            if (type == 8 && attribute == 2 && dataIndex == 0 && clock == null)
            {
                clock = capture.Slice(start);
                clockColumn = index;
                columns[index] = UiLanguage.T("Время", "Time");
            }
        }
        capture.ExpectEnd();
        if (clock == null) throw new DlmsReadException(UiLanguage.T("В профиле нет колонки часов для отбора по датам.",
            "The profile has no clock column for date-range selection."));
        var selection = new byte[] { 1, 2, 4 }.Concat(clock).Concat(RangeTime(from)).Concat(RangeTime(until))
            .Concat(new byte[] { 1, 0 }).ToArray();
        var data = new ArchiveReader(Get(7, 2, obis, selection));
        var rows = new string[data.Count(1, 10000)][];
        for (var index = 0; index < rows.Length; index++)
        {
            data.Expect(data.Count(2, columns.Length) == columns.Length);
            rows[index] = new string[columns.Length];
            for (var cell = 0; cell < columns.Length; cell++)
                rows[index][cell] = data.Value(cell == clockColumn);
        }
        data.ExpectEnd();
        return new Archive(columns, rows);
    }

    internal static byte[] RangeTime(DateTime time) => new byte[]
    {
        9, 12, (byte)(time.Year >> 8), (byte)time.Year, (byte)time.Month, (byte)time.Day,
        (byte)(time.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)time.DayOfWeek),
        (byte)time.Hour, (byte)time.Minute, (byte)time.Second, 0, 0x80, 0, 0,
    };

    private sealed class ArchiveReader
    {
        private readonly byte[] bytes;
        internal int Position { get; private set; } = 4;
        internal ArchiveReader(byte[] bytes) => this.bytes = bytes;
        internal void Expect(bool ok) { if (!ok) throw new DlmsReadException("Unsupported or invalid DLMS archive data."); }
        internal void ExpectEnd() => Expect(Position == bytes.Length);
        internal byte[] Slice(int start) => bytes.Skip(start).Take(Position - start).ToArray();
        private byte Take()
        {
            Expect(Position < bytes.Length);
            return bytes[Position++];
        }
        private int Length()
        {
            Expect(Position < bytes.Length);
            var offset = Position;
            var length = ReadLength(bytes, ref offset);
            Position = offset;
            return length;
        }
        internal int Count(byte type, int max)
        {
            Expect(Take() == type);
            var count = Length();
            Expect(count <= max);
            return count;
        }
        internal uint Number(byte type, int size)
        {
            Expect(Take() == type);
            uint number = 0;
            for (var index = 0; index < size; index++) number = number << 8 | Take();
            return number;
        }
        private byte[] Bytes(int length)
        {
            Expect(length <= bytes.Length - Position);
            var value = new byte[length];
            Buffer.BlockCopy(bytes, Position, value, 0, length);
            Position += length;
            return value;
        }
        internal byte[] Octets() { Expect(Take() == 9); return Bytes(Length()); }
        internal string Value(bool clock)
        {
            var start = Position;
            var type = Take();
            if (type == 0) return "";
            if (type == 25 || type == 9 && clock)
            {
                var data = Bytes(type == 25 ? 12 : Length());
                Expect(data.Length == 12);
                try
                {
                    var date = new DateTime(data[0] * 256 + data[1], data[2], data[3], data[5], data[6], data[7]);
                    var deviation = (short)(data[9] * 256 + data[10]);
                    if (deviation is >= -720 and <= 720)
                        return new DateTimeOffset(date, TimeSpan.FromMinutes(-deviation)).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
                    return date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                }
                catch (ArgumentException) { return BitConverter.ToString(data); }
            }
            if (type == 9) return BitConverter.ToString(Bytes(Length()));
            if (type is 10 or 12) return Encoding.UTF8.GetString(Bytes(Length()));
            var size = type switch
            {
                3 or 15 or 17 or 22 => 1, 16 or 18 => 2, 5 or 6 or 23 => 4, 20 or 21 or 24 => 8,
                _ => 0,
            };
            Expect(size != 0 && size <= bytes.Length - Position);
            Position += size;
            var reply = new byte[5 + size];
            Buffer.BlockCopy(bytes, start, reply, 4, size + 1);
            return Convert.ToString(Decode(reply), CultureInfo.InvariantCulture);
        }
    }
}
