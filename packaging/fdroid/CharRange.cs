// The Java signature is contains(char). Kotlin's generic interfaces pass
// a boxed Character and the binding generator needs the unboxing overload.
namespace Kotlin.Ranges;

public partial class CharRange
{
    public bool Contains(global::Java.Lang.Character? value) => value is not null && Contains((char)value);
}
