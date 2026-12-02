using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ModbusOpcServer;

internal sealed class DlmsReadException : IOException
{
    internal DlmsReadException(string message) : base(message) { }
}

internal sealed partial class DlmsDriver : IDeviceDriver
{
    internal const string Protocol = "DLMS/COSEM";
    private readonly DeviceConfiguration device;
    private TcpClient client;
    private DlmsHdlc hdlc;
    private NetworkStream stream;
    private int timeout, requestIndex;
    private readonly Dictionary<(ushort, string), (sbyte exponent, byte unit)> scales = new();
    private static readonly byte[] Association =
    {
        0x60, 0x1D, 0xA1, 0x09, 0x06, 0x07, 0x60, 0x85, 0x74, 0x05, 0x08, 0x01, 0x01,
        0xBE, 0x10, 0x04, 0x0E, 0x01, 0, 0, 0, 0x06, 0x5F, 0x1F, 0x04, 0, 0, 0x10, 0x14, 0x04, 0,
    };

    internal DlmsDriver(DeviceConfiguration device) => this.device = device;
    public void SetTimeout(int milliseconds) => timeout = milliseconds;

    internal static string ProtectPassword(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            if (bytes.Length is < 1 or > 64)
                throw new FormatException(UiLanguage.T("Пароль DLMS должен занимать от 1 до 64 байт.", "The DLMS password must be 1 to 64 bytes."));
            return Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.LocalMachine));
        }
        finally { Array.Clear(bytes, 0, bytes.Length); }
    }

    private byte[] BuildAssociation()
    {
        if (string.IsNullOrEmpty(device.DlmsPasswordProtected)) return Association;
        byte[] password;
        try
        {
            password = ProtectedData.Unprotect(Convert.FromBase64String(device.DlmsPasswordProtected), null, DataProtectionScope.LocalMachine);
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            throw new IOException(UiLanguage.T("Пароль DLMS недоступен на этом ПК. Введи его заново в настройках устройства.",
                "The DLMS password is unavailable on this PC. Re-enter it in the device settings."));
        }
        try
        {
            if (password.Length is < 1 or > 64) throw new IOException("Invalid stored DLMS password length.");
            var security = new byte[] { 0x8A, 2, 7, 0x80, 0x8B, 7, 0x60, 0x85, 0x74, 5, 8, 2, 1,
                0xAC, (byte)(password.Length + 2), 0x80, (byte)password.Length };
            const int headerLength = 13;
            var request = new byte[Association.Length + security.Length + password.Length];
            Buffer.BlockCopy(Association, 0, request, 0, headerLength);
            request[1] = (byte)(request.Length - 2);
            Buffer.BlockCopy(security, 0, request, headerLength, security.Length);
            Buffer.BlockCopy(password, 0, request, headerLength + security.Length, password.Length);
            Buffer.BlockCopy(Association, headerLength, request, headerLength + security.Length + password.Length, Association.Length - headerLength);
            return request;
        }
        finally { Array.Clear(password, 0, password.Length); }
    }

    internal static bool TryObis(string value, out byte[] code)
    {
        var parts = (value ?? "").Trim().Replace('-', '.').Replace(':', '.').Replace('*', '.').Split('.');
        code = new byte[6];
        if (parts.Length != code.Length) return false;
        for (var index = 0; index < parts.Length; index++)
            if (!byte.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out code[index])) return false;
        return true;
    }

    internal static bool TryObject(string value, out ushort classId, out byte attribute)
    {
        var parts = value.Split('/');
        classId = 0;
        attribute = 0;
        return parts.Length == 2 && ushort.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out classId) &&
            classId > 0 && byte.TryParse(parts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out attribute) &&
            attribute is >= 1 and <= 127;
    }

    public object Read(byte unit, TagConfiguration tag)
    {
        var decoded = Decode(Get(tag.DataBlock, tag.Function, tag.DlmsObis));
        var wanted = TagCodec.Resolve(device, tag);
        if (wanted == TagDataType.String && decoded is string || wanted == TagDataType.Boolean && decoded is bool)
            return decoded;
        if (wanted == TagDataType.Float64 && decoded is not string)
        {
            var value = Convert.ToDouble(decoded, CultureInfo.InvariantCulture);
            if (device.DlmsScaleValues && tag.Function == 2 && tag.DataBlock is 3 or 4)
                value *= Math.Pow(10, ReadScale(tag.DataBlock, tag.DlmsObis).exponent);
            return value;
        }
        throw new DlmsReadException(UiLanguage.T("Тип значения счётчика не совпадает с типом тега.",
            "The meter value does not match the selected tag type."));
    }

    internal (sbyte exponent, byte unit) ReadScale(ushort classId, string obis)
    {
        var key = (classId, obis);
        if (scales.TryGetValue(key, out var scale)) return scale;
        var reply = Get(classId, 3, obis);
        if (reply.Length != 10 || reply[4] != 2 || reply[5] != 2 || reply[6] != 15 || reply[8] != 22)
            throw new DlmsReadException(UiLanguage.T("Счётчик вернул неизвестный формат коэффициента и единицы.", "The meter returned an unknown scaler and unit format."));
        return scales[key] = ((sbyte)reply[7], reply[9]);
    }

    internal IReadOnlyList<(ushort ClassId, string Obis)> Discover(bool profiles = false)
    {
        var reply = Get(15, 2, "0.0.40.0.0.255");
        var reader = new ObjectListReader(reply);
        return reader.Read(profiles);
    }

    private byte[] Get(ushort classId, byte attribute, string obis, byte[] selection = null)
    {
        if (!TryObis(obis, out var code)) throw new FormatException("Invalid OBIS code.");
        if (client == null && hdlc == null)
        {
            if (device.DlmsSerial) hdlc = new DlmsHdlc(device, timeout);
            else
            {
                client = new TcpClient { NoDelay = true, ReceiveTimeout = timeout, SendTimeout = timeout };
                if (!client.ConnectAsync(device.Endpoint, device.Port).Wait(timeout)) throw new TimeoutException("DLMS TCP connection timed out.");
                stream = client.GetStream();
            }
            OpenAssociation();
        }
        if (hdlc != null) hdlc.SetTimeout(timeout);
        else client.ReceiveTimeout = client.SendTimeout = timeout;
        var invoke = (byte)(0xC0 | (++requestIndex & 15));
        var pdu = new byte[] { 0xC0, 1, invoke, (byte)(classId >> 8), (byte)classId, 0, 0, 0, 0, 0, 0, attribute, 0 };
        Buffer.BlockCopy(code, 0, pdu, 5, code.Length);
        if (selection != null)
        {
            pdu[12] = 1;
            Array.Resize(ref pdu, 13 + selection.Length);
            Buffer.BlockCopy(selection, 0, pdu, 13, selection.Length);
        }
        var reply = ReadGetResponse(pdu, invoke);
        if (reply[3] == 1)
        {
            var reason = reply[4] switch
            {
                3 => UiLanguage.T("Текущий профиль доступа не разрешает чтение этого объекта.", "This object is not readable with the current access profile."),
                4 or 9 or 11 => UiLanguage.T("Объект не найден. Проверь OBIS, класс и номер атрибута.",
                    "Object not found. Check the OBIS code, class and attribute."),
                _ => $"DLMS access result 0x{reply[4]:X2}.",
            };
            throw new DlmsReadException(reason);
        }
        if (reply[3] != 0) throw new IOException("Invalid DLMS result selector.");
        return reply;
    }

    private sealed class ObjectListReader
    {
        private readonly byte[] data;
        private int offset = 4;
        internal ObjectListReader(byte[] data) => this.data = data;
        internal IReadOnlyList<(ushort, string)> Read(bool profiles)
        {
            var result = new List<(ushort, string)>();
            var count = Count(1);
            for (var index = 0; index < count; index++)
            {
                Require(Count(2) == 4 && Take() == 18);
                var classId = (ushort)(Take() * 256 + Take());
                Require(Take() == 17);
                Take();
                Require(Count(9) == 6 && data.Length - offset >= 6);
                var obis = string.Join(".", new ArraySegment<byte>(data, offset, 6));
                offset += 6;
                Require(Count(2) == 2);
                var attributes = Count(1);
                bool readable = false;
                for (var attr = 0; attr < attributes; attr++)
                {
                    Require(Count(2) == 3 && Take() == 15);
                    var id = Take();
                    Require(Take() == 22);
                    var access = Take();
                    if (id == 2) readable = access is 1 or 3;
                    if (offset < data.Length && data[offset] == 0) Take();
                    else
                    {
                        var selectors = Count(1);
                        for (var selector = 0; selector < selectors; selector++)
                        {
                            Require(Take() == 17);
                            Take();
                        }
                    }
                }
                var methods = Count(1);
                for (var method = 0; method < methods; method++)
                {
                    Require(Count(2) == 2 && Take() == 15);
                    Take();
                    Require(Take() is 3 or 22);
                    Take();
                }
                if (readable && (profiles ? classId == 7 : classId is 3 or 4 || classId == 1 && obis == "0.0.96.1.0.255"))
                    result.Add((classId, obis));
            }
            Require(offset == data.Length);
            return result;
        }

        private byte Take()
        {
            Require(offset < data.Length);
            return data[offset++];
        }
        private int Count(byte type)
        {
            Require(Take() == type && offset < data.Length);
            return ReadLength(data, ref offset);
        }
        private static void Require(bool valid)
        {
            if (!valid) throw new IOException("Invalid DLMS association object list.");
        }
    }

    public void Write(byte unit, TagConfiguration tag, object value) => throw new InvalidOperationException("DLMS driver is read-only.");

    private byte[] ReadGetResponse(byte[] request, byte invoke)
    {
        using var data = new MemoryStream();
        uint expected = 1;
        while (true)
        {
            var reply = Exchange(request);
            if (reply.Length < 5 || reply[0] != 0xC4 || (reply[2] & 15) != (invoke & 15))
                throw new IOException("Unexpected DLMS GET response.");
            if (reply[1] == 1 && expected == 1) return reply;
            if (reply[1] != 2 || reply.Length < 10 || reply[3] > 1)
                throw new IOException("Invalid DLMS GET data block.");
            uint block = (uint)(reply[4] << 24 | reply[5] << 16 | reply[6] << 8 | reply[7]);
            if (block != expected) throw new IOException("Out-of-sequence DLMS GET data block.");
            if (reply[8] == 1 && reply.Length == 10) return new byte[] { 0xC4, 1, invoke, 1, reply[9] };
            if (reply[8] != 0) throw new IOException("Invalid DLMS GET data block result.");
            var offset = 9;
            var length = ReadLength(reply, ref offset);
            if (length != reply.Length - offset || length == 0 || data.Length + length > 1024 * 1024 || expected > 4096)
                throw new IOException("Invalid or oversized DLMS GET data block.");
            if (expected == 1) data.Write(new byte[] { 0xC4, 1, invoke, 0 }, 0, 4);
            data.Write(reply, offset, length);
            if (reply[3] == 1)
            {
                if (data.Length < 5) throw new IOException("Empty DLMS GET response.");
                return data.ToArray();
            }
            request = new byte[] { 0xC0, 2, invoke, reply[4], reply[5], reply[6], reply[7] };
            expected++;
        }
    }

    private static int ReadLength(byte[] bytes, ref int offset)
    {
        var length = (int)bytes[offset++];
        if (length < 128) return length;
        var count = length & 127;
        if (count is < 1 or > 3 || count > bytes.Length - offset) throw new IOException("Invalid DLMS data length.");
        length = 0;
        while (count-- > 0) length = length * 256 + bytes[offset++];
        return length;
    }

    private void OpenAssociation()
    {
        var request = BuildAssociation();
        byte[] response;
        try { response = Exchange(request); }
        finally { if (!ReferenceEquals(request, Association)) Array.Clear(request, 0, request.Length); }
        var index = 0;
        int Take()
        {
            if (index >= response.Length) throw new IOException("Truncated DLMS association reply.");
            return response[index++];
        }
        int Length()
        {
            var first = Take();
            if (first < 128) return first;
            var count = first & 127;
            if (count is < 1 or > 2) throw new IOException("Invalid DLMS association length.");
            var value = 0;
            while (count-- > 0) value = value * 256 + Take();
            return value;
        }
        if (Take() != 0x61 || Length() != response.Length - index)
            throw new IOException("Invalid DLMS AARE reply.");
        var result = -1;
        while (index < response.Length)
        {
            var field = Take();
            var length = Length();
            if (length > response.Length - index) throw new IOException("Truncated DLMS association field.");
            if (field == 0xA2 && length == 3 && response[index] == 2 && response[index + 1] == 1)
                result = response[index + 2];
            index += length;
        }
        if (result != 0 && !string.IsNullOrEmpty(device.DlmsPasswordProtected))
            throw new IOException(UiLanguage.T("Счётчик отклонил парольный профиль DLMS. Проверь пароль, адрес клиента и поддержку LLS.",
                "The meter rejected the DLMS password profile. Check the password, client address, and LLS support."));
        if (result != 0)
            throw new IOException(UiLanguage.T("Счётчик отклонил открытый профиль DLMS. Проверь адреса и разрешён ли доступ без пароля.",
                "The meter rejected public DLMS access. Check the addresses and whether access without a password is allowed."));
    }

    private byte[] Exchange(byte[] payload)
    {
        if (hdlc != null) return hdlc.Exchange(payload);
        var frame = new byte[payload.Length + 8];
        frame[1] = 1;
        void Put(int index, int word) { frame[index] = (byte)(word >> 8); frame[index + 1] = (byte)word; }
        Put(2, device.DlmsClient);
        Put(4, device.DlmsServer);
        Put(6, payload.Length);
        Buffer.BlockCopy(payload, 0, frame, 8, payload.Length);
        try { stream.Write(frame, 0, frame.Length); }
        finally { if (payload[0] == 0x60) Array.Clear(frame, 0, frame.Length); }
        var header = ReadExactly(8);
        int Word(int index) => header[index] << 8 | header[index + 1];
        var count = Word(6);
        if (Word(0) != 1 || Word(2) != device.DlmsServer || Word(4) != device.DlmsClient || count == 0 || count > 1024)
            throw new IOException(UiLanguage.T("Некорректный ответ DLMS Wrapper. Проверь порты и адреса клиента и счётчика.",
                "Invalid DLMS Wrapper reply. Check the port, client address and meter address."));
        return ReadExactly(count);
    }

    private byte[] ReadExactly(int count)
    {
        var buffer = new byte[count];
        for (var offset = 0; offset < count;)
        {
            var read = stream.Read(buffer, offset, count - offset);
            if (read == 0) throw new EndOfStreamException("DLMS connection closed before the reply was complete.");
            offset += read;
        }
        return buffer;
    }

    private static object Decode(byte[] reply)
    {
        var code = reply[4];
        int size = code switch
        {
            3 or 15 or 17 or 22 => 1, 16 or 18 => 2, 5 or 6 or 23 => 4, 20 or 21 or 24 => 8, _ => 0,
        };
        if (code is 9 or 10 or 12)
        {
            if (reply.Length < 6) throw new IOException("Truncated DLMS string.");
            var offset = 5;
            var length = ReadLength(reply, ref offset);
            if (reply.Length != offset + length) throw new IOException("Truncated DLMS string.");
            var text = Encoding.UTF8.GetString(reply, offset, length);
            if (code == 9)
            {
                foreach (var ch in text)
                    if (char.IsControl(ch) || ch == '\uFFFD') return BitConverter.ToString(reply, offset, length).Replace("-", "");
            }
            return text;
        }
        if (size == 0) throw new DlmsReadException(UiLanguage.T("Этот тип данных DLMS пока не поддерживается.",
            "This DLMS data type is not supported yet."));
        if (reply.Length != 5 + size) throw new IOException("Invalid DLMS scalar size.");
        ulong raw = 0;
        for (var index = 5; index < reply.Length; index++) raw = raw << 8 | reply[index];
        return code switch
        {
            3 => (object)(raw != 0), 15 => (sbyte)raw, 16 => (short)raw, 5 => (int)raw, 20 => (long)raw,
            23 => BitConverter.ToSingle(BitConverter.GetBytes((uint)raw), 0), 24 => BitConverter.Int64BitsToDouble((long)raw),
            _ => raw,
        };
    }

    public void Dispose() { hdlc?.Dispose(); client?.Dispose(); }
}
