using System.Runtime.InteropServices;

namespace Bwc.SecurityPolicy.NetworkList;

/// <summary>Decodes detached property-bag scalar values without losing their native VARTYPE.</summary>
public static class NetworkListPropertyVariantDecoder
{
    private const ushort VariantArray = 0x2000;
    private const ushort VariantByRef = 0x4000;
    private const ushort VariantVector = 0x1000;
    private const int VariantDataOffset = 8;

    private static readonly HashSet<string> BooleanProperties = new(StringComparer.Ordinal)
    {
        "NA_NameSetByPolicy",
        "NA_IconSetByPolicy",
        "NA_DescriptionSetByPolicy",
        "NA_CategorySetByPolicy",
        "NA_NameReadOnly",
        "NA_IconReadOnly",
        "NA_DescriptionReadOnly",
        "NA_CategoryReadOnly",
    };

    /// <summary>Preserves the observed VARTYPE and accepts only the documented class/flag types.</summary>
    public static NetworkListPropertyObservation Decode(string name, ushort variantType, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        bool supported = name == "NA_NetworkClass"
            ? variantType == (ushort)VarEnum.VT_UINT && value is uint
            : BooleanProperties.Contains(name) && variantType == (ushort)VarEnum.VT_BOOL && value is bool;
        return new NetworkListPropertyObservation(
            name,
            supported ? NetworkListPropertyReadStatus.Read : NetworkListPropertyReadStatus.Unsupported,
            variantType,
            value,
            null);
    }

    internal static NetworkListPropertyObservation DecodeNative(string name, IntPtr variant, out object? value)
    {
        ushort variantType = unchecked((ushort)Marshal.ReadInt16(variant));
        value = ReadSafeScalar(variant, variantType);
        return Decode(name, variantType, value);
    }

#if BWC_E2E
    /// <summary>Exercises the shipping raw-VARIANT decoder from E2E without substituting a managed boxed value.</summary>
    public static NetworkListPropertyObservation DecodeNativeForE2E(string name, IntPtr variant) =>
        DecodeNative(name, variant, out _);
#endif

    internal static object? ReadSafeScalar(IntPtr variant, ushort variantType)
    {
        if ((variantType & (VariantArray | VariantByRef | VariantVector)) != 0)
        {
            return null;
        }

        return (VarEnum)variantType switch
        {
            VarEnum.VT_EMPTY or VarEnum.VT_NULL => null,
            VarEnum.VT_I1 => unchecked((sbyte)Marshal.ReadByte(variant, VariantDataOffset)),
            VarEnum.VT_UI1 => Marshal.ReadByte(variant, VariantDataOffset),
            VarEnum.VT_I2 => Marshal.ReadInt16(variant, VariantDataOffset),
            VarEnum.VT_UI2 => unchecked((ushort)Marshal.ReadInt16(variant, VariantDataOffset)),
            VarEnum.VT_I4 or VarEnum.VT_INT or VarEnum.VT_ERROR => Marshal.ReadInt32(variant, VariantDataOffset),
            VarEnum.VT_UI4 or VarEnum.VT_UINT => unchecked((uint)Marshal.ReadInt32(variant, VariantDataOffset)),
            VarEnum.VT_I8 => Marshal.ReadInt64(variant, VariantDataOffset),
            VarEnum.VT_UI8 => unchecked((ulong)Marshal.ReadInt64(variant, VariantDataOffset)),
            VarEnum.VT_BOOL => Marshal.ReadInt16(variant, VariantDataOffset) != 0,
            VarEnum.VT_R4 => BitConverter.Int32BitsToSingle(Marshal.ReadInt32(variant, VariantDataOffset)),
            VarEnum.VT_R8 => BitConverter.Int64BitsToDouble(Marshal.ReadInt64(variant, VariantDataOffset)),
            _ => null,
        };
    }
}
