// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Lemoine.Core.Log;
using Lemoine.Extensions.Web.Interfaces;
using Lemoine.Extensions.Web.Responses;
using Lemoine.WebMiddleware.Handlers;
using Lemoine.WebMiddleware.Routing;

namespace Lemoine.WebMiddleware.OpenApi
{
  /// <summary>
  /// Service that returns the OpenAPI 3.1 document of all the REST services that the web service loaded,
  /// those of the plugins included
  /// </summary>
  public sealed class OpenApiService
    : IHandler
    , IResponseContentTypeSupport
  {
    static readonly ILog log = LogManager.GetLogger (typeof (OpenApiService).FullName);

    const string YAML_CONTENT_TYPE = "application/yaml";
    // Not application/json, else the response writer would serialize the document as a JSON string
    const string JSON_CONTENT_TYPE = "application/openapi+json";

    readonly IContractRouteInitializer m_routes;
    readonly HandlerMapperInitializer m_handlerMapper;
    string m_contentType = YAML_CONTENT_TYPE;

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="routes">not null</param>
    /// <param name="handlerMapper">not null</param>
    public OpenApiService (IContractRouteInitializer routes, HandlerMapperInitializer handlerMapper)
    {
      m_routes = routes ?? throw new ArgumentNullException (nameof (routes));
      m_handlerMapper = handlerMapper ?? throw new ArgumentNullException (nameof (handlerMapper));
    }

    /// <summary>
    /// <see cref="IResponseContentTypeSupport"/>
    /// </summary>
    public string GetResponseContentType () => m_contentType;

    /// <summary>
    /// Response to GET
    /// </summary>
    /// <param name="request">not null</param>
    /// <returns>the document as a string, or an <see cref="ErrorDTO"/></returns>
    public async Task<object> Get (OpenApiRequestDTO request)
    {
      var format = string.IsNullOrWhiteSpace (request.Format) ? "yaml" : request.Format.Trim ().ToLowerInvariant ();
      if (format != "yaml" && format != "json") {
        log.Error ($"Get: invalid format {request.Format}");
        m_contentType = "application/json";
        return new ErrorDTO ($"Invalid format {request.Format}, valid values: yaml, json", ErrorStatus.WrongRequestParameter);
      }

      var handlers = m_handlerMapper.ContractToHandler
        .ToDictionary (kv => kv.Key, kv => kv.Value.Item1);
      var generator = new OpenApiGenerator (m_routes.ContractsType, handlers);
      var document = generator.Generate ("Atsora Tracking web service", GetVersion (), request.Domain);
      if (format == "json") {
        m_contentType = JSON_CONTENT_TYPE;
        return await OpenApiGenerator.ToJsonAsync (document);
      }
      m_contentType = YAML_CONTENT_TYPE;
      return await OpenApiGenerator.ToYamlAsync (document);
    }

    static string GetVersion ()
    {
      var assembly = Assembly.GetEntryAssembly () ?? typeof (OpenApiService).Assembly;
      var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute> ()?.InformationalVersion
        ?? assembly.GetName ().Version?.ToString ()
        ?? "";
      // Remove the source revision metadata, for example +a1b2c3d
      var plus = version.IndexOf ('+');
      return plus < 0 ? version : version.Substring (0, plus);
    }
  }
}
