using System.Buffers.Binary;
using System.Text;

namespace GateSight.UnitTests.Inference;

internal static class MinimalOnnxModelBuilder
{
    public static byte[] BuildConstantOutputModel(
        string inputName,
        long[] inputShape,
        string outputName,
        long[] outputShape,
        float[] outputValues)
    {
        var tensorProto = EncodeTensorProto(outputShape, outputValues);
        var attrProto = EncodeTensorAttributeProto("value", tensorProto);
        var nodeProto = EncodeConstantNodeProto(outputName, attrProto);
        var inputInfo = EncodeValueInfoProto(inputName, inputShape);
        var outputInfo = EncodeValueInfoProto(outputName, outputShape);
        var graphProto = EncodeGraphProto("test_graph", nodeProto, inputInfo, outputInfo);
        var opsetProto = EncodeOpsetProto(version: 13);

        using var ms = new MemoryStream();
        WriteVarintField(ms, fieldNumber: 1, value: 8); // ir_version = 8
        WriteBytesField(ms, fieldNumber: 7, graphProto);
        WriteBytesField(ms, fieldNumber: 8, opsetProto);
        return ms.ToArray();
    }

    private static byte[] EncodeOpsetProto(long version)
    {
        using var ms = new MemoryStream();
        WriteVarintField(ms, fieldNumber: 2, version);
        return ms.ToArray();
    }

    private static byte[] EncodeGraphProto(string name, byte[] nodeProto, byte[] inputInfo, byte[] outputInfo)
    {
        using var ms = new MemoryStream();
        WriteBytesField(ms, fieldNumber: 1, nodeProto);
        WriteStringField(ms, fieldNumber: 2, name);
        WriteBytesField(ms, fieldNumber: 11, inputInfo);
        WriteBytesField(ms, fieldNumber: 12, outputInfo);
        return ms.ToArray();
    }

    private static byte[] EncodeConstantNodeProto(string outputName, byte[] attrProto)
    {
        using var ms = new MemoryStream();
        WriteStringField(ms, fieldNumber: 2, outputName);
        WriteStringField(ms, fieldNumber: 4, "Constant");
        WriteBytesField(ms, fieldNumber: 5, attrProto);
        return ms.ToArray();
    }

    private static byte[] EncodeTensorAttributeProto(string name, byte[] tensorProto)
    {
        using var ms = new MemoryStream();
        WriteStringField(ms, fieldNumber: 1, name);
        WriteBytesField(ms, fieldNumber: 5, tensorProto);
        WriteVarintField(ms, fieldNumber: 20, value: 4); // AttributeType.TENSOR
        return ms.ToArray();
    }

    private static byte[] EncodeTensorProto(long[] dims, float[] values)
    {
        using var ms = new MemoryStream();
        foreach (var d in dims)
        {
            WriteVarintField(ms, fieldNumber: 1, d);
        }

        WriteVarintField(ms, fieldNumber: 2, value: 1); // DataType.FLOAT

        var raw = new byte[values.Length * sizeof(float)];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(i * 4, 4), values[i]);
        }

        WriteBytesField(ms, fieldNumber: 9, raw); // raw_data
        return ms.ToArray();
    }

    private static byte[] EncodeValueInfoProto(string name, long[] shape)
    {
        using var shapeMs = new MemoryStream();
        foreach (var dim in shape)
        {
            using var dimMs = new MemoryStream();
            WriteVarintField(dimMs, fieldNumber: 1, dim);
            WriteBytesField(shapeMs, fieldNumber: 1, dimMs.ToArray());
        }

        using var tensorTypeMs = new MemoryStream();
        WriteVarintField(tensorTypeMs, fieldNumber: 1, value: 1); // FLOAT
        WriteBytesField(tensorTypeMs, fieldNumber: 2, shapeMs.ToArray());

        using var typeMs = new MemoryStream();
        WriteBytesField(typeMs, fieldNumber: 1, tensorTypeMs.ToArray());

        using var ms = new MemoryStream();
        WriteStringField(ms, fieldNumber: 1, name);
        WriteBytesField(ms, fieldNumber: 2, typeMs.ToArray());
        return ms.ToArray();
    }

    private static void WriteVarintField(Stream stream, int fieldNumber, long value)
    {
        WriteVarint(stream, (ulong)((fieldNumber << 3) | 0));
        WriteVarint(stream, (ulong)value);
    }

    private static void WriteStringField(Stream stream, int fieldNumber, string value) =>
        WriteBytesField(stream, fieldNumber, Encoding.UTF8.GetBytes(value));

    private static void WriteBytesField(Stream stream, int fieldNumber, byte[] data)
    {
        WriteVarint(stream, (ulong)((fieldNumber << 3) | 2));
        WriteVarint(stream, (ulong)data.Length);
        stream.Write(data, 0, data.Length);
    }

    private static void WriteVarint(Stream stream, ulong value)
    {
        while (value >= 0x80)
        {
            stream.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }

        stream.WriteByte((byte)value);
    }
}
