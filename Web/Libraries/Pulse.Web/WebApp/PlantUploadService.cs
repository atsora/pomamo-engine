// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Threading.Tasks;
using Lemoine.Core.Log;
using Lemoine.Extensions.Web.Interfaces;
using Lemoine.Extensions.Web.Responses;
using Lemoine.WebMiddleware.HttpContext;
using Microsoft.AspNetCore.Http;

namespace Pulse.Web.WebApp
{
  /// <summary>
  /// Replace the drawing of the plant page of the web app (images/plant.svg)
  ///
  /// The web app must be installed on the same computer as the web service, see <see cref="PlantFile"/>.
  /// The target is always this file: no path is taken from the request.
  /// </summary>
  public class PlantUploadService
    : IHandler
    , IHttpContextSupport
    , IBodySupport
  {
    static readonly ILog log = LogManager.GetLogger (typeof (PlantUploadService).FullName);

    static readonly string MAX_SIZE_KEY = "WebApp.Plant.MaxSize";
    static readonly int MAX_SIZE_DEFAULT = 20 * 1024 * 1024; // bytes

    Stream m_body;

    /// <summary>
    /// <see cref="IHttpContextSupport"/>
    /// </summary>
    public HttpContext HttpContext { get; set; }

    /// <summary>
    /// Post method
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public async Task<object> Post (PlantUploadRequestDTO request)
    {
      var contentType = HttpContext?.Request.ContentType;
      if (contentType is null || !contentType.StartsWith ("image/svg+xml", StringComparison.OrdinalIgnoreCase)) {
        log.Error ($"Post: unexpected content type {contentType}");
        return new ErrorDTO ("The content type image/svg+xml is expected", ErrorStatus.WrongRequestParameter);
      }
      if (m_body is null) {
        log.Error ("Post: no request body");
        return new ErrorDTO ("No drawing in the request body", ErrorStatus.WrongRequestParameter);
      }

      var plantFile = PlantFile.Find ();
      if (plantFile is null) {
        log.Error ("Post: the web app was not found on this computer");
        return new ErrorDTO ("The web app is not installed on the computer of the web service", ErrorStatus.MissingConfiguration);
      }

      if (m_body.CanSeek) {
        m_body.Seek (0, SeekOrigin.Begin);
      }
      var maxSize = Lemoine.Info.ConfigSet.LoadAndGet (MAX_SIZE_KEY, MAX_SIZE_DEFAULT);
      byte[] svg;
      try {
        svg = await PlantSvg.NormalizeAsync (m_body, maxSize);
      }
      catch (InvalidPlantSvgException ex) {
        log.Error ("Post: the drawing is refused", ex);
        return new ErrorDTO (ex.Message, ErrorStatus.WrongRequestParameter);
      }

      try {
        var backup = await plantFile.ReplaceAsync (svg);
        log.Info ($"Post: {plantFile.Path} replaced, backup={backup}");
        return new PlantUploadResponseDTO { Backup = backup };
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
        log.Error ($"Post: {plantFile.Path} could not be written", ex);
        return new ErrorDTO ("The web service could not write the drawing in the directory of the web app", ErrorStatus.MissingConfiguration);
      }
    }

    /// <summary>
    /// <see cref="IBodySupport"/>
    /// </summary>
    /// <param name="body"></param>
    public void SetBody (Stream body)
    {
      m_body = body;
    }
  }
}
