SnowBank SDK - JSON Source Code Generator
=========================================

> Generates code for custom JSON converters and proxies

This package contains a source code generator that will output optimized code for application types.

- __Containers__: application can define a _container type_ and a set of top-level _application types_ (records, structs, ...) that are exchanged with other processes as JSON.
- __Converters__: generates custom implements of `IJsonConverter<...>` for all the types in the dependency graph. Each converter can _serialize_, _pack_ and _unpack_ instances of these types, without relying on reflection at runtime.
- __Proxies__: generates a set of ReadOnly and Writable _proxies_, that expose an underlying JSON Object as a type-safe object with the same properties and types as the parent type, without having to deserialize all the properties.

## How to reference

Via NuGet, simply add a `PackageReference ` to any project that contains your application types.

Via a git sub-module, add a `ProjectReference` and flag it as a source analyzer.

```xml
<ProjectReference
	Include="..\_PATH_TO_MODULE_\SnowBank.Serialization.Json.CodeGen\SnowBank.Serialization.Json.CodeGen.csproj"
	OutputItemType="Analyzer"
	ReferenceOutputAssembly="false" />
```

This package will only be used at build time, and should not be redistributed with the rest of the application.

The generator needs the .NET 9 SDK or later (Roslyn 4.12). With an older SDK, the generator does not run and the build reports no warning: the generated members are missing.

The package holds two builds of the generator. The build that runs depends on the SDK:

| SDK | Generator |
|---|---|
| .NET 11 or later | All features, including the inference of the derived types of a `closed` class (`[JsonPolymorphic(InferClosedTypePolymorphism = true)]`). |
| .NET 9 and .NET 10 | All features except closed classes: the build reports CJSON0028 on `InferClosedTypePolymorphism = true`. |

With a `ProjectReference` to the submodule, the build for the newest compilers runs, and it needs the .NET 11 SDK.

## How to use

### Containers

In the shared assembly that contains most of your "data" types, simply create a new static class that will act as a _container_, decorate it with `[CrystalJsonConverter]`, and then add as many `[CrystalSerializable(typeof(...)]` as you have top-level data types.

The converter will walk the type dependency graph from all these types, and generate custom converters and proxies for each one. You don't need to mention any nested type or types references by properties, as they should automatically be included.

```
	[CrystalJsonConverter]
	[CrystalSerializable(typeof(User))]
	[CrystalSerializable(typeof(Order))]
	[CrystalSerializable(typeof(Product))]
	[CrystalSerializable(typeof(Role))]
	// and any other main types
	public static partial class MyAppConverters
	{

	}
```

For each of these types `T`, the generator adds a nested static class to the container (`MyAppConverters.User` for `User`), with:
- `Default`: the generated converter, an instance of the nested `JsonConverter` class, which implements `IJsonConverter<T>`
- `ToJsonText(...)`, `ToJsonBytes(...)`, `ToJsonSlice(...)`, `Deserialize(...)`, `Pack(...)` and `Unpack(...)`: shortcuts over `Default`
- `ReadOnly`: a read-only struct that implements `IJsonReadOnlyProxy<...>`, created with `ToReadOnly(...)`
- `Writable`: a mutable class that implements `IJsonWritableProxy<...>`, created with `ToMutable(...)`

The container itself gets a `GetResolver()` method that returns the resolver for all of these types.

### Examples

Example: how to serialize a type into a JSON literal (text, bytes, ...):
```c#
// generate the instance that you need to serialize into JSON...
User result = MethodThatReturnsUser();

// serialize into a string:
string jsonText = MyAppConverters.User.ToJsonText(result);

// serialize into a Slice:
Slice jsonSlice = MyAppConverters.User.ToJsonSlice(result);

// serialize into a byte[] array:
byte[] jsonBytes = MyAppConverters.User.ToJsonBytes(result);

// and back:
User user = MyAppConverters.User.Deserialize(jsonText);
```

Example: how to pack a type into a JSON Object (DOM):
```c#
// generate the instance that you need to serialize into JSON...
User result = MethodThatReturnsUser();

JsonValue json = MyAppConverters.User.Pack(result);
Console.WriteLine($"- Id: {json["Id"]}");
Console.WriteLine($"- FirstName: {json["FirstName"]}");
Console.WriteLine($"- LastName: {json["LastName"]}");
```

Example: how to unpack a JSON Object back into an instance of the original type:
```c#
JsonObject obj = new();
obj["Id"] = "ag007";
obj["FirstName"] = "James";
obj["LastName"] = "Bond";
// ...

User person = MyAppConverters.User.Unpack(obj);
Console.WriteLine($"- Id: {person.Id}");
Console.WriteLine($"- FirstName: {person.FirstName}");
Console.WriteLine($"- LastName: {person.LastName}");
```

Example: how to work with a read-only proxy for a type:
```c#
JsonObject obj = new();
obj["Id"] = "ag007";
obj["FirstName"] = "James";
obj["LastName"] = "Bond";
// ...

var person = MyAppConverters.User.ToReadOnly(obj);
Console.WriteLine($"- Id: {person.Id}");
Console.WriteLine($"- FirstName: {person.FirstName}");
Console.WriteLine($"- LastName: {person.LastName}");
```

_Observe that the read-only proxy looks identical to the original type, and note that it will only deserialize the value of a field only when it is accessed_

Example: how to work with a writable proxy for a type:
```c#
JsonObject obj = new();
// ...

var person = MyAppConverters.User.ToMutable(obj);
person.Id = "ag007";
person.FirstName = "James";
person.LastName = "Bond";

JsonValue updated = person.ToJsonValue();
Console.WriteLine($"- Id: {updated["Id"]}");
Console.WriteLine($"- FirstName: {updated["FirstName"]}");
Console.WriteLine($"- LastName: {updated["LastName"]}");
```

_Observe that the writable proxy looks identical to the original type, and note that only the properties you set change: the other fields of the JSON object keep their values_

Example: how to get a `ICrystalJsonTypeResolver` that will use the generated converters for all the known types in the container.

```c#
public static T Decode<T>(JsonObject obj)
{

	// this returns a resolver that will map all the application types in the container to the generated converters
	var resolver = MyAppConverters.GetResolver();

	// get a converter for a known type:
	if (!resolver.TryGetConverterFor<T>(out var converter))
	{
		throw new InvalidOperationException("Type not supported");
	}

	// use the converter to deserialize a T instance
	return converter.Unpack(obj, resolver);
}

var obj = new JsonObject() { ["Id"] = "ag007", ["FirstName"] = "James", ["LastName"] = "Bond" };
var person = Decode<User>(obj);
Console.WriteLine($"- Id: {person.Id}");
Console.WriteLine($"- FirstName: {person.FirstName}");
Console.WriteLine($"- LastName: {person.LastName}");
```
