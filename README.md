# WhyNull

**`NullReferenceException` messages that tell you what was null.**

```csharp
var city = order.Customer.Address.City.ToUpper();
```

| | In your log |
|---|---|
| Before | `Object reference not set to an instance of an object.` |
| After | `order.Customer.Address was null when reading City` |

Install the package and rebuild. No code changes, no configuration, no extra DLL to ship.

```
dotnet add package WhyNull
```

Works with .NET Framework 4.8, .NET 10 and .NET 11 (including the new runtime async).

## More examples

| Code | Message |
|---|---|
| `order.Items[1].Name` | `order.Items[1] was null when reading Name` |
| `order.Items.FirstOrDefault().Name` | `order.Items.FirstOrDefault() was null when reading Name` |
| `customer.Save(invoice)` | `customer was null when calling Save()` |
| `foreach (var item in items)` | `items was null when enumerating it` |
| `(int)row.Value` | `row.Value was null when converting it to int` |
| `(await client.GetAsync()).Body` | `(await client.GetAsync()) was null when reading Body` |

## How it works

.NET usually knows which *line* failed, but not which *step* inside the line
([dotnet/runtime#3858](https://github.com/dotnet/runtime/issues/3858), open since 2015).

WhyNull does not try to find that out after the crash. Right after the C# compiler finishes, it adds a small check
in front of every operation that would fail on null, together with the name of the value:

```
callvirt  Customer::get_Address
dup
brtrue    OK
ldstr     "order.Customer.Address"
ldstr     "reading City"
call      WhyNull.NullReferenceMessage::Create
throw
OK:
callvirt  Address::get_City
```

What stays the same:

- The exception is still a `NullReferenceException`, thrown at the same moment, so existing `catch` blocks keep working.
- Arguments still run first: in `customer.Save(CreateInvoice())` the invoice is created before the failure.
- A null that is only passed along is not an error and is never checked.
- Code that WhyNull does not understand is left exactly as it was.

## Settings

```xml
<PropertyGroup>
  <!-- Turn it off, for example in one configuration -->
  <WhyNullEnabled>false</WhyNullEnabled>
  <!-- Leave some types alone, for example hot loops -->
  <WhyNullExclude>MyApp.Math.*;MyApp.Parser</WhyNullExclude>
</PropertyGroup>
```

To skip one method or class, declare this attribute anywhere in your project and use it:

```csharp
internal sealed class WhyNullIgnoreAttribute : System.Attribute { }
```

## What it costs

The checks are real code, so they are not free. Measured on very large libraries (Roslyn and Newtonsoft.Json):

- DLL size: 25% to 32% larger.
- First run: slower, because there is more code for the JIT to compile.
- After warm-up: a small slowdown that depends on the code. Measure your own hot paths, and exclude them if needed.

## Good to know

- Only your own project is changed, not the libraries it uses.
- In Release builds the C# compiler removes some local variables. The message then shows where the value came from,
  for example `GetOrder().Customer` instead of `order.Customer`.
- When there is no reliable name, the message gives the type: `A value of type Customer was null when reading Name`.
- `item.ToString()` on a generic `T item` is not covered yet and keeps the original message.
- Names from your source code appear in exception messages. Do not show those messages to end users.
- .NET Framework, Release: for a method that *called* the failing one, the stack trace may show the next line.
  This happens with every `throw` statement on .NET Framework.

## How it is tested

- 81 scenarios are compiled with and without WhyNull, and must behave the same: result, side effects, exception type,
  stack trace. They run on .NET Framework 4.8, .NET 10 and .NET 11, in Debug and Release (`test.ps1`).
  Stack traces are not compared in Release on .NET Framework and with runtime async, where line numbers are approximate anyway.
- The C# compiler (Roslyn) and Newtonsoft.Json are processed with about 99,000 checks. Their output stays
  byte-for-byte identical, and ILVerify reports no new problems (`tests/RealLibraries/run.ps1`).

## License

MIT
