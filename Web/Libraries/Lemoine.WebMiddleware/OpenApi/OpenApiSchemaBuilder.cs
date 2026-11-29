// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Lemoine.Core.Log;
using Lemoine.Extensions.Web.Attributes;
using Microsoft.OpenApi;

namespace Lemoine.WebMiddleware.OpenApi
{
  /// <summary>
  /// How a type is (de)serialized by the web service, which changes its schema
  /// </summary>
  public enum OpenApiSchemaContext
  {
    /// <summary>
    /// Response body: System.Text.Json with the enums as strings and the null values omitted
    /// (<see cref="Lemoine.Core.Extensions.Web.ResponseWriter"/>)
    /// </summary>
    Response,
    /// <summary>
    /// Request body: System.Text.Json with its default options, the enums as numbers
    /// (<see cref="Contracts.JsonContractInitializer"/>)
    /// </summary>
    RequestBody,
    /// <summary>
    /// Path or query parameter: converted from a string by the converters of the web service,
    /// the enums by name, whatever their case, and the lists comma-separated
    /// </summary>
    Parameter,
  }

  /// <summary>
  /// Build the JSON schemas of the contract types into the components of an OpenAPI document,
  /// following the serialization of the web service
  /// </summary>
  public sealed class OpenApiSchemaBuilder
  {
    static readonly ILog log = LogManager.GetLogger (typeof (OpenApiSchemaBuilder).FullName);

    readonly OpenApiDocument m_document;
    readonly IDictionary<(Type, OpenApiSchemaContext), string> m_names = new Dictionary<(Type, OpenApiSchemaContext), string> ();

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="document">not null, with its components already set</param>
    public OpenApiSchemaBuilder (OpenApiDocument document)
    {
      if (document is null) {
        log.Fatal ("OpenApiSchemaBuilder: null document");
        throw new ArgumentNullException (nameof (document));
      }
      m_document = document;
      m_document.Components ??= new OpenApiComponents ();
      m_document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema> ();
    }

    /// <summary>
    /// Schema of a type: a reference to a component schema for the object types,
    /// an inline schema otherwise
    /// </summary>
    /// <param name="type">not null</param>
    /// <param name="context">how the type is serialized</param>
    /// <returns>not null</returns>
    public IOpenApiSchema GetSchema (Type type, OpenApiSchemaContext context)
    {
      if (type is null) {
        log.Fatal ("GetSchema: null type");
        throw new ArgumentNullException (nameof (type));
      }

      var underlyingType = Nullable.GetUnderlyingType (type);
      if (underlyingType is not null) {
        return GetSchema (underlyingType, context);
      }

      if (TryGetPrimitiveSchema (type, out var primitive)) {
        return primitive;
      }

      if (type.IsEnum) {
        return GetEnumSchema (type, context);
      }

      if (IsAny (type)) {
        return new OpenApiSchema ();
      }

      var dictionaryValueType = GetDictionaryValueType (type);
      if (dictionaryValueType is not null) {
        return new OpenApiSchema {
          Type = JsonSchemaType.Object,
          AdditionalProperties = GetSchema (dictionaryValueType, context),
        };
      }

      var itemType = GetItemType (type);
      if (itemType is not null) {
        return new OpenApiSchema {
          Type = JsonSchemaType.Array,
          Items = GetSchema (itemType, context),
        };
      }

      return GetObjectSchemaReference (type, context);
    }

    /// <summary>
    /// Is a property serialized by System.Text.Json?
    /// </summary>
    /// <param name="property">not null</param>
    /// <returns></returns>
    public static bool IsSerialized (PropertyInfo property)
    {
      if (property.GetIndexParameters ().Length > 0) {
        return false;
      }
      if (property.GetMethod is null || !property.GetMethod.IsPublic || property.GetMethod.IsStatic) {
        return false;
      }
      var ignore = property.GetCustomAttribute<JsonIgnoreAttribute> ();
      return ignore is null || ignore.Condition != JsonIgnoreCondition.Always;
    }

    /// <summary>
    /// Is a property non-nullable, a value type or a reference type annotated as non-nullable?
    /// </summary>
    /// <param name="property">not null</param>
    /// <returns></returns>
    public static bool IsNonNullable (PropertyInfo property)
    {
      if (property.PropertyType.IsValueType) {
        return Nullable.GetUnderlyingType (property.PropertyType) is null;
      }
      try {
        return new NullabilityInfoContext ().Create (property).ReadState == NullabilityState.NotNull;
      }
      catch (Exception ex) {
        log.Error ($"IsNonNullable: nullability of {property.DeclaringType}.{property.Name} could not be read", ex);
        return false;
      }
    }

    /// <summary>
    /// Description of a property, from its <see cref="ApiMemberAttribute"/>
    /// </summary>
    /// <param name="property">not null</param>
    /// <returns>nullable</returns>
    public static string? GetDescription (PropertyInfo property)
    {
      var description = property.GetCustomAttribute<ApiMemberAttribute> ()?.Description;
      return string.IsNullOrWhiteSpace (description) ? null : description;
    }

    IOpenApiSchema GetObjectSchemaReference (Type type, OpenApiSchemaContext context)
    {
      // The parameters are flat: an object parameter is described by its request body schema
      var effectiveContext = context == OpenApiSchemaContext.Parameter ? OpenApiSchemaContext.RequestBody : context;
      if (!m_names.TryGetValue ((type, effectiveContext), out var name)) {
        name = GetComponentName (type, effectiveContext);
        m_names[(type, effectiveContext)] = name;
        var schema = new OpenApiSchema {
          Type = JsonSchemaType.Object,
          Properties = new Dictionary<string, IOpenApiSchema> (),
        };
        // Registered before its properties are built, for the recursive types
        m_document.Components!.Schemas![name] = schema;
        FillObjectSchema (schema, type, effectiveContext);
      }
      return new OpenApiSchemaReference (name, m_document);
    }

    void FillObjectSchema (OpenApiSchema schema, Type type, OpenApiSchemaContext context)
    {
      var required = new HashSet<string> ();
      foreach (var property in GetSerializedProperties (type)) {
        var propertyName = property.GetCustomAttribute<JsonPropertyNameAttribute> ()?.Name ?? property.Name;
        if (schema.Properties!.ContainsKey (propertyName)) {
          continue; // Property hidden by a derived class (new)
        }
        var propertySchema = GetSchema (property.PropertyType, context);
        var description = GetDescription (property);
        if (description is not null) {
          propertySchema = WithDescription (propertySchema, description);
        }
        schema.Properties![propertyName] = propertySchema;
        // In a response, the null values are omitted and the other ones are always written
        if (context == OpenApiSchemaContext.Response && IsNonNullable (property)) {
          required.Add (propertyName);
        }
      }
      if (required.Any ()) {
        schema.Required = required;
      }
    }

    /// <summary>
    /// Serialized properties of a type, in a stable order: base types first, then the declaration order
    /// </summary>
    /// <param name="type">not null</param>
    /// <returns></returns>
    public static IEnumerable<PropertyInfo> GetSerializedProperties (Type type)
    {
      var properties = type.IsInterface
        ? new[] { type }.Concat (type.GetInterfaces ()).SelectMany (i => i.GetProperties (BindingFlags.Public | BindingFlags.Instance))
        : type.GetProperties (BindingFlags.Public | BindingFlags.Instance);
      return properties
        .Where (IsSerialized)
        .OrderBy (p => GetDepth (p.DeclaringType))
        .ThenBy (p => p.MetadataToken);
    }

    static int GetDepth (Type? type)
    {
      var depth = 0;
      for (var t = type?.BaseType; t is not null; t = t.BaseType) {
        ++depth;
      }
      return depth;
    }

    /// <summary>
    /// A schema with a description: a reference keeps its target and gets the description next to it
    /// </summary>
    static IOpenApiSchema WithDescription (IOpenApiSchema schema, string description)
    {
      switch (schema) {
      case OpenApiSchemaReference reference:
        return new OpenApiSchemaReference (reference.Reference.Id!, reference.Reference.HostDocument) { Description = description };
      case OpenApiSchema inline:
        inline.Description = description;
        return inline;
      default:
        return schema;
      }
    }

    string GetComponentName (Type type, OpenApiSchemaContext context)
    {
      var name = GetTypeName (type);
      if (context == OpenApiSchemaContext.RequestBody && m_names.Any (kv => kv.Key.Item2 == OpenApiSchemaContext.Response && kv.Value == name)) {
        name += "Input";
      }
      if (m_document.Components!.Schemas!.ContainsKey (name)) {
        name = (type.FullName ?? type.Name).Replace ('.', '_').Replace ('+', '_').Replace ('`', '_');
        if (context == OpenApiSchemaContext.RequestBody) {
          name += "Input";
        }
        var baseName = name;
        for (var i = 2; m_document.Components.Schemas.ContainsKey (name); ++i) {
          name = $"{baseName}{i}";
        }
      }
      return name;
    }

    static string GetTypeName (Type type)
    {
      if (!type.IsGenericType) {
        return type.Name;
      }
      var baseName = type.Name.Substring (0, type.Name.IndexOf ('`'));
      return baseName + "Of" + string.Join ("And", type.GetGenericArguments ().Select (GetTypeName));
    }

    IOpenApiSchema GetEnumSchema (Type type, OpenApiSchemaContext context)
    {
      var isFlags = type.IsDefined (typeof (FlagsAttribute), false);
      if (context == OpenApiSchemaContext.RequestBody) {
        return new OpenApiSchema {
          Type = JsonSchemaType.Integer,
          Description = $"{type.Name}: {string.Join (", ", Enum.GetValues (type).Cast<object> ().Select (v => $"{Convert.ToInt64 (v)} = {v}"))}"
            + (isFlags ? " (flags, to add)" : ""),
        };
      }
      var names = Enum.GetNames (type);
      var schema = new OpenApiSchema {
        Type = JsonSchemaType.String,
      };
      if (isFlags) {
        schema.Description = $"{type.Name} flags, comma-separated: {string.Join (", ", names)}";
      }
      else {
        schema.Enum = names.Select (n => (JsonNode)JsonValue.Create (n)!).ToList ();
        if (context == OpenApiSchemaContext.Parameter) {
          schema.Description = $"{type.Name}, case-insensitive";
        }
      }
      return schema;
    }

    static bool TryGetPrimitiveSchema (Type type, out IOpenApiSchema schema)
    {
      OpenApiSchema? s = null;
      if (type == typeof (string) || type == typeof (char)) {
        s = new OpenApiSchema { Type = JsonSchemaType.String };
      }
      else if (type == typeof (bool)) {
        s = new OpenApiSchema { Type = JsonSchemaType.Boolean };
      }
      else if (type == typeof (int) || type == typeof (short) || type == typeof (sbyte) || type == typeof (byte) || type == typeof (ushort)) {
        s = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" };
      }
      else if (type == typeof (long) || type == typeof (uint) || type == typeof (ulong)) {
        s = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64" };
      }
      else if (type == typeof (float)) {
        s = new OpenApiSchema { Type = JsonSchemaType.Number, Format = "float" };
      }
      else if (type == typeof (double)) {
        s = new OpenApiSchema { Type = JsonSchemaType.Number, Format = "double" };
      }
      else if (type == typeof (decimal)) {
        s = new OpenApiSchema { Type = JsonSchemaType.Number };
      }
      else if (type == typeof (DateTime) || type == typeof (DateTimeOffset)) {
        s = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time" };
      }
      else if (type == typeof (DateOnly)) {
        s = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date" };
      }
      else if (type == typeof (TimeOnly)) {
        s = new OpenApiSchema { Type = JsonSchemaType.String, Format = "time" };
      }
      else if (type == typeof (TimeSpan)) {
        s = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Duration [-][d.]hh:mm:ss[.fffffff]" };
      }
      else if (type == typeof (Guid)) {
        s = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
      }
      else if (type == typeof (Uri)) {
        s = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri" };
      }
      else if (type == typeof (byte[])) {
        s = new OpenApiSchema { Type = JsonSchemaType.String, Format = "byte" };
      }
      schema = s!;
      return s is not null;
    }

    static bool IsAny (Type type) =>
      type == typeof (object)
      || type == typeof (JsonElement)
      || type == typeof (JsonDocument)
      || typeof (JsonNode).IsAssignableFrom (type)
      || type.FullName == "Newtonsoft.Json.Linq.JToken" || type.FullName == "Newtonsoft.Json.Linq.JObject";

    static Type? GetDictionaryValueType (Type type)
    {
      var dictionaryInterface = new[] { type }
        .Concat (type.GetInterfaces ())
        .FirstOrDefault (i => i.IsGenericType
          && (i.GetGenericTypeDefinition () == typeof (IDictionary<,>) || i.GetGenericTypeDefinition () == typeof (IReadOnlyDictionary<,>)));
      if (dictionaryInterface is null) {
        return typeof (IDictionary).IsAssignableFrom (type) ? typeof (object) : null;
      }
      return dictionaryInterface.GetGenericArguments ()[1];
    }

    static Type? GetItemType (Type type)
    {
      if (type.IsArray) {
        return type.GetElementType ();
      }
      var enumerableInterface = new[] { type }
        .Concat (type.GetInterfaces ())
        .FirstOrDefault (i => i.IsGenericType && i.GetGenericTypeDefinition () == typeof (IEnumerable<>));
      if (enumerableInterface is not null) {
        return enumerableInterface.GetGenericArguments ()[0];
      }
      return typeof (IEnumerable).IsAssignableFrom (type) ? typeof (object) : null;
    }
  }
}
