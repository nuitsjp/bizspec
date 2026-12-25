using System.Reflection;
using Codeer.Friendly.Windows;
using MessagePack;
using MessagePack.Formatters;
using MessagePack.Resolvers;

namespace BizSpec.Testing.Wpf;

// .NET 9 以降は BinaryFormatter がないため、Friendly のプロセス間通信を MessagePack で行う。
// Friendly の CustomSerializer.md のサンプルに従う。この型のアセンブリは対象プロセスにも読み込まれる。
public sealed class FriendlySerializer : ICustomSerializer
{
    internal sealed class IntPtrFormatter : IMessagePackFormatter<IntPtr>
    {
        public void Serialize(ref MessagePackWriter writer, IntPtr value, MessagePackSerializerOptions options) => writer.Write(value.ToInt64());
        public IntPtr Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options) => new(reader.ReadInt64());
    }

    private static readonly MessagePackSerializerOptions Options = MessagePackSerializerOptions.Standard.WithResolver(
        CompositeResolver.Create([new IntPtrFormatter()], [TypelessContractlessStandardResolver.Instance]));

    public object Deserialize(byte[] bin) => MessagePackSerializer.Typeless.Deserialize(bin, Options)!;
    public byte[] Serialize(object obj) => MessagePackSerializer.Typeless.Serialize(obj, Options);
    public Assembly[] GetRequiredAssemblies() => [GetType().Assembly, typeof(MessagePackSerializer).Assembly, typeof(KeyAttribute).Assembly];
}
