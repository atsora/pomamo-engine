// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Lemoine.Core.Log;
using Lemoine.Extensions.Web.Attributes;
using Lemoine.Extensions.Web.Interfaces;
using Lemoine.Extensions.Web.Responses;
using Microsoft.OpenApi;

namespace Lemoine.WebMiddleware.OpenApi
{
  /// <summary>
  /// Generate the OpenAPI 3.1 document of the REST services of the web service
  /// from their request DTOs: <see cref="RouteAttribute"/>, <see cref="ApiAttribute"/>,
  /// <see cref="ApiMemberAttribute"/>, <see cref="ApiResponseAttribute"/> and <see cref="IReturn{TResp}"/>
  ///
  /// The request is bound as the web service does it (<see cref="Contracts.JsonContractInitializer"/>):
  /// the path parameters of the route, then the query string for all the other properties,
  /// and for POST / PUT / PATCH the JSON body, except when the handler reads the body itself
  /// (<see cref="IBodySupport"/>). The responses are the type of <see cref="IReturn{TResp}"/>,
  /// or an <see cref="ErrorDTO"/>, both with the HTTP status 200.
  /// </summary>
  public sealed class OpenApiGenerator
  {
    static readonly ILog log = LogManager.GetLogger (typeof (OpenApiGenerator).FullName);

    /// <summary>
    /// Name of the shared culture parameter
    /// </summary>
    public const string CULTURE_PARAMETER = "culture";

    /// <summary>
    /// Name of the security scheme: the JWT access token
    /// </summary>
    public const string BEARER_SCHEME = "bearer";

    static readonly string[] BODY_METHODS = { "POST", "PUT", "PATCH" };

    readonly IEnumerable<Type> m_contracts;
    readonly IReadOnlyDictionary<Type, Type> m_handlers;

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="contracts">request DTOs, with a <see cref="RouteAttribute"/>, not null</param>
    /// <param name="handlers">handler type of each request DTO, nullable</param>
    public OpenApiGenerator (IEnumerable<Type> contracts, IReadOnlyDictionary<Type, Type>? handlers = null)
    {
      if (contracts is null) {
        log.Fatal ("OpenApiGenerator: null contracts");
        throw new ArgumentNullException (nameof (contracts));
      }
      m_contracts = contracts;
      m_handlers = handlers ?? new Dictionary<Type, Type> ();
    }

    /// <summary>
    /// Domain of a route: its first segment, for example Reason for /Reason/CurrentReason
    /// </summary>
    /// <param name="endpoint">not null</param>
    /// <returns></returns>
    public static string GetDomain (string endpoint) =>
      endpoint.Split ('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault () ?? "";

    /// <summary>
    /// Generate the document
    /// </summary>
    /// <param name="title">title of the document, not null</param>
    /// <param name="version">version of the web service, not null</param>
    /// <param name="domain">only the routes of this domain (first segment of the path, case-insensitive), all if null or empty</param>
    /// <returns>not null</returns>
    public OpenApiDocument Generate (string title, string version, string? domain = null)
    {
      var document = new OpenApiDocument {
        Info = new OpenApiInfo {
          Title = title,
          Version = version,
          Description = "Generated from the request DTOs of the web service. "
            + "An error is returned with the HTTP status 200 as an ErrorDTO, an exception with the status 500 as an ExceptionDTO.",
          Extensions = new Dictionary<string, IOpenApiExtension> {
            ["x-generated"] = new JsonNodeExtension (JsonValue.Create (true)),
          },
        },
        Paths = new OpenApiPaths (),
        Components = new OpenApiComponents {
          Schemas = new Dictionary<string, IOpenApiSchema> (),
          Parameters = new Dictionary<string, IOpenApiParameter> {
            [CULTURE_PARAMETER] = new OpenApiParameter {
              Name = CULTURE_PARAMETER,
              In = ParameterLocation.Query,
              Required = false,
              Description = "Language of the translated strings, for example fr or de. Default: the Accept-Language header",
              Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            },
          },
          SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme> {
            [BEARER_SCHEME] = new OpenApiSecurityScheme {
              Type = SecuritySchemeType.Http,
              Scheme = "bearer",
              BearerFormat = "JWT",
              Description = "AccessToken returned by /User/Permissions, /User/ValidateAuthenticationCode or /User/RenewToken. "
                + "By default it is optional: it is required only if the configuration key Authentication.Required of the web service is true (default: false). "
                + "The services that never require it have an empty security, the ones that always require it have only this scheme. "
                + "If the access is refused, an ErrorDTO with the status AuthorizationError is returned, with the HTTP status 200",
            },
          },
        },
        Tags = new HashSet<OpenApiTag> (),
      };
      // Policy "default" of the web service: the token is required or not, according to the configuration
      document.Security = new List<OpenApiSecurityRequirement> { new OpenApiSecurityRequirement (), CreateBearerRequirement (document) };
      var schemaBuilder = new OpenApiSchemaBuilder (document);

      var routes = m_contracts
        .SelectMany (c => c.GetCustomAttributes<RouteAttribute> ().Select ((r, i) => (Contract: c, Route: r, Index: i)))
        .Where (x => string.IsNullOrEmpty (domain) || string.Equals (GetDomain (x.Route.Endpoint), domain, StringComparison.InvariantCultureIgnoreCase))
        .OrderBy (x => NormalizePath (x.Route.Endpoint), StringComparer.Ordinal)
        .ThenBy (x => x.Route.Method.ToUpperInvariant (), StringComparer.Ordinal)
        .ThenBy (x => x.Contract.FullName, StringComparer.Ordinal)
        .ToList ();

      var operationIds = new HashSet<string> ();
      var tags = new SortedSet<string> (StringComparer.Ordinal);
      foreach (var (contract, route, index) in routes) {
        var path = NormalizePath (route.Endpoint);
        var method = new HttpMethod (route.Method.ToUpperInvariant ());
        if (!document.Paths.TryGetValue (path, out var pathItemInterface)) {
          pathItemInterface = new OpenApiPathItem ();
          document.Paths[path] = pathItemInterface;
        }
        var pathItem = (OpenApiPathItem)pathItemInterface;
        if (pathItem.Operations?.ContainsKey (method) ?? false) {
          log.Warn ($"Generate: route {method} {path} of {contract} already declared, skip it");
          continue;
        }
        var tag = GetDomain (route.Endpoint);
        tags.Add (tag);
        var operation = CreateOperation (document, schemaBuilder, contract, route, index, tag, operationIds);
        pathItem.AddOperation (method, operation);
      }
      foreach (var tag in tags) {
        document.Tags.Add (new OpenApiTag { Name = tag });
      }
      // So that the references to the components are resolved
      document.RegisterComponents ();
      return document;
    }

    /// <summary>
    /// Path of an endpoint in the document: without its trailing slash
    /// </summary>
    static string NormalizePath (string endpoint)
    {
      var path = endpoint.TrimEnd ('/');
      return string.IsNullOrEmpty (path) ? "/" : path;
    }

    OpenApiOperation CreateOperation (OpenApiDocument document, OpenApiSchemaBuilder schemaBuilder, Type contract, RouteAttribute route, int routeIndex, string tag, ISet<string> operationIds)
    {
      var api = contract.GetCustomAttribute<ApiAttribute> ();
      var operation = new OpenApiOperation {
        OperationId = GetOperationId (contract, routeIndex, operationIds),
        Summary = string.IsNullOrWhiteSpace (route.Summary) ? api?.Description : route.Summary,
        Description = JoinDescriptions (api?.Description, route.Notes),
        Tags = new HashSet<OpenApiTagReference> { new OpenApiTagReference (tag, document) },
        Parameters = new List<IOpenApiParameter> (),
        Responses = new OpenApiResponses (),
        Extensions = new Dictionary<string, IOpenApiExtension> {
          ["x-contract"] = new JsonNodeExtension (JsonValue.Create (contract.FullName ?? contract.Name)),
        },
      };

      var pathParameters = GetPathParameters (route.Endpoint);
      var properties = OpenApiSchemaBuilder.GetSerializedProperties (contract)
        .Where (p => p.SetMethod?.IsPublic ?? false)
        .ToList ();
      foreach (var pathParameter in pathParameters) {
        var property = contract.GetProperty (pathParameter);
        operation.Parameters.Add (new OpenApiParameter {
          Name = pathParameter,
          In = ParameterLocation.Path,
          Required = true,
          Description = property is null ? null : OpenApiSchemaBuilder.GetDescription (property),
          Schema = property is null
            ? new OpenApiSchema { Type = JsonSchemaType.String }
            : schemaBuilder.GetSchema (property.PropertyType, OpenApiSchemaContext.Parameter),
        });
      }

      var isBodyMethod = BODY_METHODS.Contains (route.Method.ToUpperInvariant ());
      var handlerReadsBody = m_handlers.TryGetValue (contract, out var handler) && typeof (IBodySupport).IsAssignableFrom (handler);
      var otherProperties = properties
        .Where (p => !pathParameters.Contains (p.Name))
        .ToList ();
      if (isBodyMethod && !handlerReadsBody) {
        operation.RequestBody = new OpenApiRequestBody {
          Required = false,
          Description = "JSON body. The properties may be given in the query string too",
          Content = new Dictionary<string, IOpenApiMediaType> {
            ["application/json"] = new OpenApiMediaType { Schema = schemaBuilder.GetSchema (contract, OpenApiSchemaContext.RequestBody) },
          },
        };
      }
      else {
        foreach (var property in otherProperties) {
          if (property.Name.Equals (CULTURE_PARAMETER, StringComparison.InvariantCultureIgnoreCase)) {
            continue;
          }
          operation.Parameters.Add (CreateQueryParameter (schemaBuilder, property));
        }
        if (isBodyMethod) {
          operation.RequestBody = CreateBodyReadByService (schemaBuilder, contract, handler);
        }
      }
      operation.Parameters.Add (new OpenApiParameterReference (CULTURE_PARAMETER, document));

      SetSecurity (operation, document, contract);
      AddResponses (operation, schemaBuilder, contract, handler);
      return operation;
    }

    static OpenApiSecurityRequirement CreateBearerRequirement (OpenApiDocument document) =>
      new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference (BEARER_SCHEME, document)] = new List<string> () };

    /// <summary>
    /// Security of an operation, with the same rules as <see cref="ContractRouteInitializerExtensions.AddContract"/>:
    /// <see cref="AllowAnonymousAttribute"/> first, then <see cref="AuthorizeAttribute"/>, else the one of the document
    /// </summary>
    static void SetSecurity (OpenApiOperation operation, OpenApiDocument document, Type contract)
    {
      if (contract.GetCustomAttribute<AllowAnonymousAttribute> () is not null) {
        operation.Security = new List<OpenApiSecurityRequirement> ();
      }
      else if (contract.GetCustomAttributes<AuthorizeAttribute> ().Any ()) {
        operation.Security = new List<OpenApiSecurityRequirement> { CreateBearerRequirement (document) };
      }
    }

    /// <summary>
    /// Body of a service that reads it itself (<see cref="IBodySupport"/>): the <see cref="ApiBodyAttribute"/>
    /// of the request DTO, else the second type argument of GenericPostOnlyNoCacheService, else an undeclared body
    /// </summary>
    static OpenApiRequestBody CreateBodyReadByService (OpenApiSchemaBuilder schemaBuilder, Type contract, Type? handler)
    {
      var source = $"Body read by the service itself ({handler?.Name})";
      var apiBody = contract.GetCustomAttribute<ApiBodyAttribute> ();
      if (apiBody is not null) {
        IOpenApiSchema schema = apiBody.Type is null
          ? CreateNonJsonBodySchema (schemaBuilder, contract, apiBody.ContentType)
          : schemaBuilder.GetSchema (apiBody.Type, OpenApiSchemaContext.RequestBody);
        return new OpenApiRequestBody {
          Required = apiBody.IsRequired,
          Description = string.IsNullOrEmpty (apiBody.Description) ? source : $"{apiBody.Description}. {source}",
          Content = new Dictionary<string, IOpenApiMediaType> {
            [apiBody.ContentType] = new OpenApiMediaType { Schema = schema },
          },
        };
      }

      var postDtoType = GetGenericPostDtoType (handler);
      if (postDtoType is not null) {
        return new OpenApiRequestBody {
          Required = true,
          Description = $"{source}, deserialized into {postDtoType.Name}",
          Content = new Dictionary<string, IOpenApiMediaType> {
            ["application/json"] = new OpenApiMediaType { Schema = schemaBuilder.GetSchema (postDtoType, OpenApiSchemaContext.RequestBody) },
          },
        };
      }

      log.Warn ($"CreateBodyReadByService: the body of {contract.FullName} is not declared, add an ApiBody attribute");
      return new OpenApiRequestBody {
        Required = false,
        Description = $"{source}: its format is not declared by the request DTO (ApiBody attribute)",
        Content = new Dictionary<string, IOpenApiMediaType> {
          ["application/json"] = new OpenApiMediaType { Schema = new OpenApiSchema () },
        },
      };
    }

    static IOpenApiSchema CreateNonJsonBodySchema (OpenApiSchemaBuilder schemaBuilder, Type contract, string contentType)
    {
      if (contentType.StartsWith ("text/", StringComparison.InvariantCultureIgnoreCase)) {
        return new OpenApiSchema { Type = JsonSchemaType.String };
      }
      if (contentType.Equals ("multipart/form-data", StringComparison.InvariantCultureIgnoreCase)) {
        var formSchema = new OpenApiSchema {
          Type = JsonSchemaType.Object,
          Properties = new Dictionary<string, IOpenApiSchema> {
            ["file"] = new OpenApiSchema { ContentMediaType = "application/octet-stream", Description = "File: the first file of the form, whatever its field name is" },
          },
          Required = new HashSet<string> { "file" },
        };
        // The other fields of the form are the properties of the request DTO whose ParameterType is form
        foreach (var property in OpenApiSchemaBuilder.GetSerializedProperties (contract)
          .Where (p => string.Equals (p.GetCustomAttribute<ApiMemberAttribute> ()?.ParameterType, "form", StringComparison.InvariantCultureIgnoreCase))) {
          var fieldSchema = schemaBuilder.GetSchema (property.PropertyType, OpenApiSchemaContext.Parameter);
          if (fieldSchema is OpenApiSchema inlineSchema) {
            inlineSchema.Description = OpenApiSchemaBuilder.GetDescription (property);
          }
          formSchema.Properties[property.Name] = fieldSchema;
        }
        return formSchema;
      }
      // Binary content (OpenAPI 3.1: no schema type, a content media type)
      return new OpenApiSchema { ContentMediaType = contentType };
    }

    /// <summary>
    /// Second type argument of GenericPostOnlyNoCacheService&lt;TRequest, TPost&gt; in the base types of the handler
    /// </summary>
    static Type? GetGenericPostDtoType (Type? handler)
    {
      for (var type = handler; type is not null; type = type.BaseType) {
        if (type.IsGenericType && type.GetGenericTypeDefinition ().Name.StartsWith ("GenericPostOnlyNoCacheService`", StringComparison.Ordinal)) {
          var arguments = type.GetGenericArguments ();
          return arguments.Length == 2 ? arguments[1] : null;
        }
      }
      return null;
    }

    static OpenApiParameter CreateQueryParameter (OpenApiSchemaBuilder schemaBuilder, PropertyInfo property)
    {
      var schema = schemaBuilder.GetSchema (property.PropertyType, OpenApiSchemaContext.Parameter);
      var parameter = new OpenApiParameter {
        Name = property.Name,
        In = ParameterLocation.Query,
        Required = property.GetCustomAttribute<ApiMemberAttribute> ()?.IsRequired ?? false,
        Description = OpenApiSchemaBuilder.GetDescription (property),
        Schema = schema,
      };
      if (schema.Type == JsonSchemaType.Array) {
        // Comma-separated list
        parameter.Style = ParameterStyle.Form;
        parameter.Explode = false;
      }
      return parameter;
    }

    static void AddResponses (OpenApiOperation operation, OpenApiSchemaBuilder schemaBuilder, Type contract, Type? handler)
    {
      // The legacy services (namespace Lemoine.DTO) return their own ErrorDTO, of the same namespace as the request DTO
      var errorType = (contract.Namespace is null ? null : contract.Assembly.GetType ($"{contract.Namespace}.ErrorDTO", false))
        ?? typeof (ErrorDTO);
      var errorSchema = schemaBuilder.GetSchema (errorType, OpenApiSchemaContext.Response);
      var responseType = GetResponseType (contract);
      var isBinary = typeof (IEnumerable<byte[]>).IsAssignableFrom (responseType)
        && typeof (IResponseContentTypeSupport).IsAssignableFrom (handler);
      IOpenApiSchema okSchema = responseType is null
        ? new OpenApiSchema ()
        : new OpenApiSchema {
          AnyOf = new List<IOpenApiSchema> {
            schemaBuilder.GetSchema (responseType, OpenApiSchemaContext.Response),
            errorSchema,
          },
        };
      operation.Responses!["200"] = isBinary ? new OpenApiResponse {
        Description = "Binary content, with its own content type, or an ErrorDTO in case of error",
        Content = new Dictionary<string, IOpenApiMediaType> {
          ["*/*"] = new OpenApiMediaType { Schema = new OpenApiSchema { ContentMediaType = "application/octet-stream" } },
          ["application/json"] = new OpenApiMediaType { Schema = errorSchema },
        },
      } : new OpenApiResponse {
        Description = responseType is null
          ? "Response, whose type is not declared by IReturn<T>, or an ErrorDTO"
          : $"{responseType.Name}, or an ErrorDTO in case of error",
        Content = new Dictionary<string, IOpenApiMediaType> {
          ["application/json"] = new OpenApiMediaType { Schema = okSchema },
        },
      };

      var exceptionSchema = schemaBuilder.GetSchema (typeof (ExceptionDTO), OpenApiSchemaContext.Response);
      foreach (var apiResponse in contract.GetCustomAttributes<ApiResponseAttribute> ()) {
        var code = ((int)apiResponse.HttpStatusCode).ToString ();
        if (operation.Responses.ContainsKey (code)) {
          continue;
        }
        var response = new OpenApiResponse { Description = apiResponse.Description };
        if (code == "500") {
          response.Content = new Dictionary<string, IOpenApiMediaType> {
            ["application/json"] = new OpenApiMediaType { Schema = exceptionSchema },
          };
        }
        operation.Responses[code] = response;
      }
      if (!operation.Responses.ContainsKey ("500")) {
        operation.Responses["500"] = new OpenApiResponse {
          Description = "Unexpected exception",
          Content = new Dictionary<string, IOpenApiMediaType> {
            ["application/json"] = new OpenApiMediaType { Schema = exceptionSchema },
          },
        };
      }
    }

    /// <summary>
    /// Response type of a request DTO, from its <see cref="IReturn{TResp}"/> interface
    /// </summary>
    /// <param name="contract">not null</param>
    /// <returns>null if not declared</returns>
    public static Type? GetResponseType (Type contract) =>
      contract.GetInterfaces ()
        .FirstOrDefault (i => i.IsGenericType && i.GetGenericTypeDefinition () == typeof (IReturn<>))
        ?.GetGenericArguments ()[0];

    static IList<string> GetPathParameters (string endpoint) =>
      endpoint.Split ('/', StringSplitOptions.RemoveEmptyEntries)
        .Where (s => s.StartsWith ('{') && s.EndsWith ('}'))
        .Select (s => s.Substring (1, s.Length - 2))
        .ToList ();

    static string GetOperationId (Type contract, int routeIndex, ISet<string> operationIds)
    {
      var baseName = contract.Name;
      foreach (var suffix in new[] { "RequestDTO", "DTO", "Request" }) {
        if (baseName.EndsWith (suffix, StringComparison.Ordinal) && baseName.Length > suffix.Length) {
          baseName = baseName.Substring (0, baseName.Length - suffix.Length);
          break;
        }
      }
      var name = routeIndex == 0 ? baseName : $"{baseName}{routeIndex + 1}";
      var candidate = name;
      for (var i = 2; operationIds.Contains (candidate); ++i) {
        candidate = $"{name}_{i}";
      }
      operationIds.Add (candidate);
      return candidate;
    }

    static string? JoinDescriptions (params string?[] descriptions)
    {
      var parts = descriptions
        .Where (d => !string.IsNullOrWhiteSpace (d))
        .Select (d => d!.Trim ())
        .Distinct ()
        .ToList ();
      return parts.Any () ? string.Join ("\n\n", parts) : null;
    }

    /// <summary>
    /// Serialize a document in YAML, OpenAPI 3.1
    /// </summary>
    /// <param name="document">not null</param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public static async Task<string> ToYamlAsync (OpenApiDocument document, CancellationToken cancellationToken = default) =>
      await document.SerializeAsYamlAsync (OpenApiSpecVersion.OpenApi3_1, cancellationToken);

    /// <summary>
    /// Serialize a document in JSON, OpenAPI 3.1
    /// </summary>
    /// <param name="document">not null</param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public static async Task<string> ToJsonAsync (OpenApiDocument document, CancellationToken cancellationToken = default) =>
      await document.SerializeAsJsonAsync (OpenApiSpecVersion.OpenApi3_1, cancellationToken);
  }
}
