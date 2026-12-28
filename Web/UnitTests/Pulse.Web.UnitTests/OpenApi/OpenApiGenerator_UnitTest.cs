// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Lemoine.Extensions.Web.Attributes;
using Lemoine.Extensions.Web.Interfaces;
using Lemoine.WebMiddleware.Assemblies;
using Lemoine.WebMiddleware.Handlers;
using Lemoine.WebMiddleware.OpenApi;
using Lemoine.WebMiddleware.Routing;
using Microsoft.OpenApi;
using NUnit.Framework;

#nullable enable

namespace Pulse.Web.UnitTests.OpenApi
{
  /// <summary>
  /// Unit tests of <see cref="OpenApiGenerator"/>
  /// </summary>
  [TestFixture]
  public class OpenApiGenerator_UnitTest
  {
    /// <summary>
    /// Status of the test response
    /// </summary>
    public enum TestStatus
    {
      /// <summary>Ok</summary>
      Ok = 0,
      /// <summary>Ko</summary>
      Ko = 1,
    }

    /// <summary>
    /// Recursive response type
    /// </summary>
    public class TestNodeDTO
    {
      /// <summary>Name, never null</summary>
      public string Name { get; set; } = "";
      /// <summary>Comment, nullable</summary>
      public string? Comment { get; set; }
      /// <summary>Value type, always written</summary>
      public int Weight { get; set; }
      /// <summary>Nullable value type</summary>
      public double? Ratio { get; set; }
      /// <summary>Enum, as a string in a response</summary>
      public TestStatus Status { get; set; }
      /// <summary>Recursion</summary>
      public List<TestNodeDTO>? Children { get; set; }
      /// <summary>Dictionary</summary>
      public Dictionary<string, int>? Counts { get; set; }
      /// <summary>Not serialized</summary>
      [System.Text.Json.Serialization.JsonIgnore]
      public int Ignored { get; set; }
    }

    /// <summary>
    /// GET request with a path parameter and query parameters
    /// </summary>
    [Api ("Test GET")]
    [ApiResponse (System.Net.HttpStatusCode.InternalServerError, "Oops")]
    [Route ("/TestNode/", "GET", Summary = "Get a node", Notes = "To use with ?NodeId=")]
    [Route ("/TestNode/Get/{NodeId}", "GET", Summary = "Get a node")]
    public class TestGetRequestDTO : IReturn<TestNodeDTO>
    {
      /// <summary>Node id</summary>
      [ApiMember (Name = "NodeId", Description = "Node id", ParameterType = "path", DataType = "int", IsRequired = true)]
      public int NodeId { get; set; }
      /// <summary>Ids, comma-separated</summary>
      [ApiMember (Name = "Ids", Description = "Ids", ParameterType = "query", DataType = "string", IsRequired = false)]
      public IList<int>? Ids { get; set; }
      /// <summary>Enum, by name in the query string</summary>
      public TestStatus Status { get; set; }
      /// <summary>Read-only, not bound</summary>
      public string ReadOnly => "";
    }

    /// <summary>
    /// POST request whose JSON body is the request DTO
    /// </summary>
    [Api ("Test POST")]
    [Route ("/TestNode/Save", "POST", Summary = "Save a node")]
    public class TestPostRequestDTO : IReturn<TestNodeDTO>
    {
      /// <summary>Name</summary>
      public string? Name { get; set; }
      /// <summary>Enum, as a number in a request body</summary>
      public TestStatus Status { get; set; }
    }

    /// <summary>
    /// POST request whose body is read by the handler itself
    /// </summary>
    [Api ("Test POST with a body read by the service")]
    [Route ("/Other/Upload/{NodeId}", "POST", Summary = "Upload")]
    public class TestBodyRequestDTO
    {
      /// <summary>Node id</summary>
      public int NodeId { get; set; }
      /// <summary>Query parameter</summary>
      public string? Name { get; set; }
    }

    /// <summary>
    /// Handler that reads the body itself
    /// </summary>
    public class TestBodyService : IHandler, IBodySupport
    {
      /// <summary>Set the body</summary>
      public void SetBody (Stream body) { }
      /// <summary>POST</summary>
      public Task<object> Post (TestBodyRequestDTO request) => Task.FromResult<object> ("");
    }

    /// <summary>
    /// POST request whose JSON body, read by the handler itself, is declared by ApiBody
    /// </summary>
    [Route ("/Other/Ranges", "POST", Summary = "Ranges")]
    [ApiBody (typeof (Lemoine.Web.CommonRequestDTO.RangesPostDTO), Description = "Ranges")]
    public class TestApiBodyRequestDTO : IReturn<TestNodeDTO>
    {
      /// <summary>Query parameter</summary>
      public int NodeId { get; set; }
    }

    /// <summary>
    /// POST request whose raw body, read by the handler itself, is declared by ApiBody
    /// </summary>
    [Route ("/Other/Raw", "POST", Summary = "Raw")]
    [ApiBody ("application/octet-stream")]
    public class TestRawBodyRequestDTO : IReturn<TestNodeDTO>
    {
    }

    /// <summary>
    /// POST request of a service that derives from GenericPostOnlyNoCacheService
    /// </summary>
    [Route ("/Other/GenericPost", "POST", Summary = "Generic POST")]
    public class TestGenericPostRequestDTO : IReturn<TestNodeDTO>
    {
    }

    /// <summary>
    /// Body of <see cref="TestGenericPostRequestDTO"/>
    /// </summary>
    public class TestGenericPostDTO
    {
      /// <summary>Comment</summary>
      public string? Comment { get; set; }
    }

    /// <summary>
    /// Handler of <see cref="TestGenericPostRequestDTO"/>, whose body is a <see cref="TestGenericPostDTO"/>
    /// </summary>
    public class TestGenericPostService : Lemoine.Web.GenericPostOnlyNoCacheService<TestGenericPostRequestDTO, TestGenericPostDTO>
    {
      /// <summary>POST</summary>
      public override Task<object> PostAsync (TestGenericPostDTO postDto) => Task.FromResult<object> (postDto);
    }

    /// <summary>
    /// Request that never requires a token, with a binary response
    /// </summary>
    [Route ("/Security/Anonymous", "GET", Summary = "Anonymous")]
    [AllowAnonymous]
    public class TestAnonymousRequestDTO : IReturn<ICollection<byte[]>>
    {
    }

    /// <summary>
    /// Handler of <see cref="TestAnonymousRequestDTO"/>
    /// </summary>
    public class TestBinaryService : IHandler, IResponseContentTypeSupport
    {
      /// <summary>Content type</summary>
      public string GetResponseContentType () => "image/png";
      /// <summary>GET</summary>
      public Task<object> Get (TestAnonymousRequestDTO request) => Task.FromResult<object> (Array.Empty<byte> ());
    }

    /// <summary>
    /// Request that always requires a token
    /// </summary>
    [Route ("/Security/Authorize", "GET", Summary = "Authorize")]
    [Authorize]
    public class TestAuthorizeRequestDTO : IReturn<TestNodeDTO>
    {
    }

    /// <summary>
    /// Request whose body is a form
    /// </summary>
    [Route ("/Security/Form", "POST", Summary = "Form")]
    [ApiBody ("multipart/form-data")]
    public class TestFormRequestDTO : IReturn<TestNodeDTO>
    {
      /// <summary>Field of the form</summary>
      [ApiMember (Name = "NodeId", Description = "Node id", ParameterType = "form", DataType = "int", IsRequired = false)]
      public int? NodeId { get; set; }
      /// <summary>Query parameter only</summary>
      public string? Name { get; set; }
    }

    static readonly Type[] TEST_CONTRACTS = { typeof (TestGetRequestDTO), typeof (TestPostRequestDTO), typeof (TestBodyRequestDTO),
      typeof (TestApiBodyRequestDTO), typeof (TestRawBodyRequestDTO), typeof (TestGenericPostRequestDTO) };

    static OpenApiDocument GenerateTestDocument (string? domain = null) =>
      new OpenApiGenerator (TEST_CONTRACTS, new Dictionary<Type, Type> {
        [typeof (TestBodyRequestDTO)] = typeof (TestBodyService),
        [typeof (TestApiBodyRequestDTO)] = typeof (TestBodyService),
        [typeof (TestRawBodyRequestDTO)] = typeof (TestBodyService),
        [typeof (TestGenericPostRequestDTO)] = typeof (TestGenericPostService),
      })
        .Generate ("Test", "1.0", domain);

    static OpenApiOperation GetOperation (OpenApiDocument document, string path, HttpMethod method)
    {
      Assert.That (document.Paths.ContainsKey (path), Is.True, $"missing path {path}");
      var operations = document.Paths[path].Operations;
      Assert.That (operations, Is.Not.Null);
      Assert.That (operations!.ContainsKey (method), Is.True, $"missing {method} {path}");
      return operations[method];
    }

    static IOpenApiSchema GetComponent (OpenApiDocument document, string name)
    {
      Assert.That (document.Components?.Schemas?.ContainsKey (name) ?? false, Is.True, $"missing schema {name}");
      return document.Components!.Schemas![name];
    }

    /// <summary>
    /// The paths, without their trailing slash, the path and query parameters, the shared culture parameter
    /// </summary>
    [Test]
    public void TestGetParameters ()
    {
      var document = GenerateTestDocument ();
      Assert.That (document.Paths.Keys, Is.EquivalentTo (new[] { "/TestNode", "/TestNode/Get/{NodeId}", "/TestNode/Save", "/Other/Upload/{NodeId}",
        "/Other/Ranges", "/Other/Raw", "/Other/GenericPost" }));

      var byPath = GetOperation (document, "/TestNode/Get/{NodeId}", HttpMethod.Get);
      var parameters = byPath.Parameters!;
      var nodeId = parameters.Single (p => p.Name == "NodeId");
      var ids = parameters.Single (p => p.Name == "Ids");
      var status = parameters.Single (p => p.Name == "Status");
      Assert.Multiple (() => {
        Assert.That (byPath.OperationId, Is.EqualTo ("TestGet2"));
        Assert.That (byPath.Summary, Is.EqualTo ("Get a node"));
        Assert.That (byPath.Tags!.Select (t => t.Name), Is.EquivalentTo (new[] { "TestNode" }));
        Assert.That (nodeId.In, Is.EqualTo (ParameterLocation.Path));
        Assert.That (nodeId.Required, Is.True);
        Assert.That (nodeId.Schema!.Type, Is.EqualTo (JsonSchemaType.Integer));
        Assert.That (ids.In, Is.EqualTo (ParameterLocation.Query));
        Assert.That (ids.Schema!.Type, Is.EqualTo (JsonSchemaType.Array));
        Assert.That (ids.Explode, Is.False);
        Assert.That (status.Schema!.Type, Is.EqualTo (JsonSchemaType.String));
        Assert.That (status.Schema.Enum!.Select (e => e.ToString ()), Is.EquivalentTo (new[] { "Ok", "Ko" }));
        Assert.That (parameters.Any (p => p.Name == "ReadOnly"), Is.False);
        Assert.That (parameters.OfType<OpenApiParameterReference> ().Select (p => p.Reference.Id), Is.EquivalentTo (new[] { OpenApiGenerator.CULTURE_PARAMETER }));
      });

      var byQuery = GetOperation (document, "/TestNode", HttpMethod.Get);
      var nodeIdQuery = byQuery.Parameters!.Single (p => p.Name == "NodeId");
      Assert.Multiple (() => {
        Assert.That (byQuery.OperationId, Is.EqualTo ("TestGet"));
        Assert.That (byQuery.Description, Does.Contain ("To use with ?NodeId="));
        Assert.That (nodeIdQuery.In, Is.EqualTo (ParameterLocation.Query));
        Assert.That (nodeIdQuery.Required, Is.True);
      });
    }

    /// <summary>
    /// The response schema: IReturn type or ErrorDTO, null values omitted, enums as strings
    /// </summary>
    [Test]
    public void TestResponse ()
    {
      var document = GenerateTestDocument ();
      var operation = GetOperation (document, "/TestNode", HttpMethod.Get);
      var okSchema = operation.Responses!["200"].Content!["application/json"].Schema!;
      Assert.That (okSchema.AnyOf!.OfType<OpenApiSchemaReference> ().Select (r => r.Reference.Id), Is.EquivalentTo (new[] { "TestNodeDTO", "ErrorDTO" }));
      Assert.That (operation.Responses.ContainsKey ("500"), Is.True);

      var node = GetComponent (document, "TestNodeDTO");
      Assert.Multiple (() => {
        Assert.That (node.Properties!.Keys, Is.EqualTo (new[] { "Name", "Comment", "Weight", "Ratio", "Status", "Children", "Counts" }));
        Assert.That (node.Required, Is.EquivalentTo (new[] { "Name", "Weight", "Status" }));
        Assert.That (node.Properties["Status"].Type, Is.EqualTo (JsonSchemaType.String));
        Assert.That (node.Properties["Children"].Items, Is.InstanceOf<OpenApiSchemaReference> ());
        Assert.That (node.Properties["Counts"].AdditionalProperties!.Type, Is.EqualTo (JsonSchemaType.Integer));
        Assert.That (node.Properties["Ratio"].Format, Is.EqualTo ("double"));
      });
    }

    /// <summary>
    /// A POST body: the request DTO with the enums as numbers, or a free body when the handler reads it
    /// </summary>
    [Test]
    public void TestPostBody ()
    {
      var document = GenerateTestDocument ();
      var save = GetOperation (document, "/TestNode/Save", HttpMethod.Post);
      var bodySchema = save.RequestBody!.Content!["application/json"].Schema;
      Assert.That (bodySchema, Is.InstanceOf<OpenApiSchemaReference> ());
      var body = GetComponent (document, ((OpenApiSchemaReference)bodySchema!).Reference.Id!);
      Assert.Multiple (() => {
        Assert.That (body.Properties!["Status"].Type, Is.EqualTo (JsonSchemaType.Integer));
        Assert.That (save.Parameters!.Count, Is.EqualTo (1)); // culture only
      });

      var upload = GetOperation (document, "/Other/Upload/{NodeId}", HttpMethod.Post);
      Assert.Multiple (() => {
        Assert.That (upload.RequestBody!.Description, Does.Contain (nameof (TestBodyService)));
        Assert.That (upload.Parameters!.Select (p => p.Name), Is.EquivalentTo (new[] { "NodeId", "Name", OpenApiGenerator.CULTURE_PARAMETER }));
        Assert.That (upload.Responses!["200"].Description, Does.Contain ("not declared"));
      });
    }

    /// <summary>
    /// The body of a service that reads it itself: declared by ApiBody (JSON or raw),
    /// or the second type argument of GenericPostOnlyNoCacheService
    /// </summary>
    [Test]
    public void TestBodyReadByService ()
    {
      var document = GenerateTestDocument ();

      var ranges = GetOperation (document, "/Other/Ranges", HttpMethod.Post);
      var rangesSchema = ranges.RequestBody!.Content!["application/json"].Schema;
      Assert.That (rangesSchema, Is.InstanceOf<OpenApiSchemaReference> ());
      var rangesBody = GetComponent (document, ((OpenApiSchemaReference)rangesSchema!).Reference.Id!);
      Assert.Multiple (() => {
        Assert.That (ranges.RequestBody.Required, Is.True);
        Assert.That (ranges.RequestBody.Description, Does.StartWith ("Ranges"));
        Assert.That (rangesBody.Properties!["Ranges"].Type, Is.EqualTo (JsonSchemaType.Array));
        Assert.That (ranges.Parameters!.Select (p => p.Name), Is.EquivalentTo (new[] { "NodeId", OpenApiGenerator.CULTURE_PARAMETER }));
      });

      var raw = GetOperation (document, "/Other/Raw", HttpMethod.Post);
      Assert.Multiple (() => {
        Assert.That (raw.RequestBody!.Content!.Keys, Is.EquivalentTo (new[] { "application/octet-stream" }));
        Assert.That (((OpenApiSchema)raw.RequestBody.Content["application/octet-stream"].Schema!).ContentMediaType, Is.EqualTo ("application/octet-stream"));
      });

      var genericPost = GetOperation (document, "/Other/GenericPost", HttpMethod.Post);
      var genericSchema = genericPost.RequestBody!.Content!["application/json"].Schema;
      Assert.Multiple (() => {
        Assert.That (genericPost.RequestBody.Description, Does.Contain (nameof (TestGenericPostDTO)));
        Assert.That (genericSchema, Is.InstanceOf<OpenApiSchemaReference> ());
      });
    }

    /// <summary>
    /// The security of the operations (AllowAnonymous, Authorize, default policy), the fields of a form, a binary response
    /// </summary>
    [Test]
    public async Task TestSecurityFormBinaryAsync ()
    {
      var document = new OpenApiGenerator (new[] { typeof (TestAnonymousRequestDTO), typeof (TestAuthorizeRequestDTO), typeof (TestFormRequestDTO) },
        new Dictionary<Type, Type> {
          [typeof (TestAnonymousRequestDTO)] = typeof (TestBinaryService),
          [typeof (TestFormRequestDTO)] = typeof (TestBodyService),
        }).Generate ("Test", "1.0");
      // Checked in the serialized document, where an empty security must be kept
      var json = System.Text.Json.Nodes.JsonNode.Parse (await OpenApiGenerator.ToJsonAsync (document))!;
      var paths = json["paths"]!;
      var anonymous = paths["/Security/Anonymous"]!["get"]!;
      var form = paths["/Security/Form"]!["post"]!;
      var fields = form["requestBody"]!["content"]!["multipart/form-data"]!["schema"]!["properties"]!.AsObject ();
      Assert.Multiple (() => {
        Assert.That (json["components"]!["securitySchemes"]!["bearer"]!["scheme"]!.ToString (), Is.EqualTo ("bearer"));
        Assert.That (json["security"]!.ToJsonString (), Is.EqualTo ("[{},{\"bearer\":[]}]"));
        Assert.That (anonymous["security"]?.ToJsonString (), Is.EqualTo ("[]"));
        Assert.That (paths["/Security/Authorize"]!["get"]!["security"]?.ToJsonString (), Is.EqualTo ("[{\"bearer\":[]}]"));
        Assert.That (form["security"], Is.Null);
        Assert.That (fields.Select (x => x.Key), Is.EqualTo (new[] { "file", "NodeId" }));
        Assert.That (fields["NodeId"]!["description"]!.ToString (), Is.EqualTo ("Node id"));
        Assert.That (anonymous["responses"]!["200"]!["content"]!.AsObject ().Select (x => x.Key), Is.EqualTo (new[] { "*/*", "application/json" }));
      });
    }

    /// <summary>
    /// The domain filter
    /// </summary>
    [Test]
    public void TestDomain ()
    {
      var document = GenerateTestDocument ("testnode");
      Assert.Multiple (() => {
        Assert.That (document.Paths.Keys, Has.All.StartsWith ("/TestNode"));
        Assert.That (document.Paths, Has.Count.EqualTo (3));
        Assert.That (document.Tags!.Select (t => t.Name), Is.EquivalentTo (new[] { "TestNode" }));
      });
    }

    /// <summary>
    /// The document of all the REST services of the web service, as <see cref="OpenApiService"/> builds it:
    /// valid, and read back without any error
    /// </summary>
    [Test]
    public async Task TestWebServiceDocumentAsync ()
    {
      var assemblies = new List<Assembly> {
        typeof (Lemoine.Web.Cache.FlushCacheService).Assembly,
        typeof (Pulse.Web.Machine.GroupService).Assembly,
        typeof (OpenApiService).Assembly,
        typeof (Lemoine.WebService.ServiceHelper).Assembly,
      };
      var assembliesResolver = new ServiceAssembliesFromList (assemblies);
      var routes = new ContractRouteInitializerAssemblies (assembliesResolver);
      var handlerMapper = new HandlerMapperInitializer (routes, assembliesResolver);
      var handlers = handlerMapper.ContractToHandler.ToDictionary (kv => kv.Key, kv => kv.Value.Item1);
      var document = new OpenApiGenerator (routes.ContractsType, handlers).Generate ("Atsora Tracking web service", "1.0");

      var errors = document.Validate (ValidationRuleSet.GetDefaultRuleSet ()).ToList ();
      Assert.That (errors, Is.Empty, string.Join ("\n", errors.Select (e => $"{e.Pointer}: {e.Message}")));

      var openApi = GetOperation (document, "/OpenApi/{Domain}", HttpMethod.Get);
      Assert.That (openApi.Parameters!.Single (p => p.Name == "Domain").In, Is.EqualTo (ParameterLocation.Path));
      var currentReason = GetOperation (document, "/Reason/CurrentReason/Get/{MachineId}", HttpMethod.Get);
      Assert.That (currentReason.Responses!["200"].Content!["application/json"].Schema!.AnyOf!.OfType<OpenApiSchemaReference> ().First ().Reference.Id,
        Is.EqualTo ("CurrentReasonResponseDTO"));
      // Legacy service: its response type and its own ErrorDTO (namespace Lemoine.DTO)
      var lastShift = GetOperation (document, "/GetLastShift", HttpMethod.Get);
      var lastShiftResponses = lastShift.Responses!["200"].Content!["application/json"].Schema!.AnyOf!.OfType<OpenApiSchemaReference> ()
        .Select (r => r.Reference.Id).ToList ();
      Assert.Multiple (() => {
        Assert.That (lastShiftResponses[0], Is.EqualTo ("LastShiftDTO"));
        Assert.That (GetComponent (document, lastShiftResponses[1]!).Properties!["Status"].Enum!.Select (e => e.ToString ()), Does.Contain ("PERMANENT"));
      });
      var reasonSave = GetOperation (document, "/ReasonSave/Post", HttpMethod.Post);
      Assert.That (reasonSave.RequestBody!.Content!["application/json"].Schema, Is.InstanceOf<OpenApiSchemaReference> ());

      var yaml = await OpenApiGenerator.ToYamlAsync (document);
      // To write the document into a file, for example to compare it with a contract of atracking-graphql/rest
      var output = Environment.GetEnvironmentVariable ("OPENAPI_OUTPUT");
      if (!string.IsNullOrEmpty (output)) {
        await File.WriteAllTextAsync (output, yaml);
      }
      Assert.That (yaml, Does.StartWith ("openapi: '3.1"));
      var json = await OpenApiGenerator.ToJsonAsync (document);
      var read = OpenApiDocument.Parse (json, "json");
      Assert.Multiple (() => {
        Assert.That (read.Diagnostic?.Errors, Is.Empty, string.Join ("\n", read.Diagnostic?.Errors.Select (e => e.ToString ()) ?? Array.Empty<string> ()));
        Assert.That (read.Document?.Paths.Count, Is.EqualTo (document.Paths.Count));
      });
    }

    /// <summary>
    /// The web service OpenApi: YAML by default, JSON, a domain, an invalid format
    /// </summary>
    [Test]
    public async Task TestServiceAsync ()
    {
      var assembliesResolver = new ServiceAssembliesFromList (new List<Assembly> { typeof (Pulse.Web.Machine.GroupService).Assembly, typeof (OpenApiService).Assembly });
      var routes = new ContractRouteInitializerAssemblies (assembliesResolver);
      var handlerMapper = new HandlerMapperInitializer (routes, assembliesResolver);
      Assert.That (handlerMapper.ContractToHandler[typeof (OpenApiRequestDTO)].Item1, Is.EqualTo (typeof (OpenApiService)));

      var service = new OpenApiService (routes, handlerMapper);
      var yaml = await service.Get (new OpenApiRequestDTO { Domain = "Reason" });
      Assert.Multiple (() => {
        Assert.That (service.GetResponseContentType (), Is.EqualTo ("application/yaml"));
        Assert.That (yaml, Is.InstanceOf<string> ());
        Assert.That ((string)yaml, Does.Contain ("/Reason/CurrentReason"));
        Assert.That ((string)yaml, Does.Not.Contain ("/Machine/"));
      });

      var json = await service.Get (new OpenApiRequestDTO { Format = "JSON" });
      Assert.Multiple (() => {
        Assert.That (service.GetResponseContentType (), Is.EqualTo ("application/openapi+json"));
        Assert.That ((string)json, Does.StartWith ("{"));
      });

      var error = await service.Get (new OpenApiRequestDTO { Format = "xml" });
      Assert.Multiple (() => {
        Assert.That (service.GetResponseContentType (), Is.EqualTo ("application/json"));
        Assert.That (error, Is.InstanceOf<Lemoine.Extensions.Web.Responses.ErrorDTO> ());
      });
    }
  }
}
