// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;

namespace Lemoine.Extensions.Web.Attributes
{
  /// <summary>
  /// Body of the POST / PUT / PATCH requests of a request DTO whose service reads the body itself
  /// (IBodySupport), for the documentation of the web service (OpenAPI).
  ///
  /// Without it, the body of such a service is not documented, unless the service derives from
  /// GenericPostOnlyNoCacheService, whose second type argument is the body.
  /// </summary>
  [AttributeUsage (AttributeTargets.Class, AllowMultiple = false)]
  public sealed class ApiBodyAttribute : Attribute
  {
    /// <summary>
    /// JSON body, deserialized into <paramref name="type"/>
    /// </summary>
    /// <param name="type">not null</param>
    public ApiBodyAttribute (Type type)
    {
      Type = type ?? throw new ArgumentNullException (nameof (type));
      ContentType = "application/json";
    }

    /// <summary>
    /// Body that is not JSON, for example text/plain, application/octet-stream or multipart/form-data
    /// </summary>
    /// <param name="contentType">not null or empty</param>
    public ApiBodyAttribute (string contentType)
    {
      if (string.IsNullOrEmpty (contentType)) {
        throw new ArgumentNullException (nameof (contentType));
      }
      ContentType = contentType;
    }

    /// <summary>
    /// Type the JSON body is deserialized into, null if the body is not JSON
    /// </summary>
    public Type Type { get; }

    /// <summary>
    /// Content type of the body
    /// </summary>
    public string ContentType { get; }

    /// <summary>
    /// Description of the body
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// Is the body required? Default: true
    /// </summary>
    public bool IsRequired { get; set; } = true;
  }
}
