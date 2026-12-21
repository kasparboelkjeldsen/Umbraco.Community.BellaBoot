using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Tests;

public class OpenApiCatalogTests
{
    private const string Spec = """
    {
      "openapi": "3.0.1",
      "info": { "title": "Umbraco Management API", "version": "1.0" },
      "paths": {
        "/umbraco/management/api/v1/document/{id}": {
          "parameters": [ { "name": "id", "in": "path", "required": true, "schema": { "type": "string", "format": "uuid" } } ],
          "get": {
            "operationId": "GetDocumentById",
            "tags": [ "Document" ],
            "summary": "Gets a document by id",
            "parameters": [ { "name": "culture", "in": "query", "schema": { "type": "string" } } ],
            "responses": { "200": { "description": "ok" } }
          }
        },
        "/umbraco/management/api/v1/document": {
          "post": {
            "operationId": "PostDocument",
            "tags": [ "Document" ],
            "summary": "Creates a document",
            "requestBody": {
              "content": { "application/json": { "schema": { "$ref": "#/components/schemas/CreateDocumentRequestModel" } } }
            },
            "responses": { "201": { "description": "created" } }
          }
        },
        "/umbraco/management/api/v1/document-type/root": {
          "get": {
            "operationId": "GetDocumentTypeRoot",
            "tags": [ "Document Type" ],
            "summary": "Lists root document types",
            "responses": { "200": { "description": "ok" } }
          }
        },
        "/umbraco/management/api/v1/tree": {
          "post": {
            "operationId": "PostTree",
            "tags": [ "Tree" ],
            "requestBody": {
              "content": { "application/json": { "schema": { "$ref": "#/components/schemas/TreeNodeModel" } } }
            },
            "responses": { "200": { "description": "ok" } }
          }
        }
      },
      "components": {
        "schemas": {
          "CreateDocumentRequestModel": {
            "type": "object",
            "properties": {
              "name": { "type": "string" },
              "parent": { "$ref": "#/components/schemas/ReferenceModel" },
              "kind": { "type": "string", "enum": [ "Draft", "Published" ] }
            }
          },
          "ReferenceModel": {
            "type": "object",
            "properties": { "referenceId": { "type": "string", "format": "uuid" } }
          },
          "TreeNodeModel": {
            "type": "object",
            "properties": {
              "label": { "type": "string" },
              "children": { "type": "array", "items": { "$ref": "#/components/schemas/TreeNodeModel" } }
            }
          }
        }
      }
    }
    """;

    private static OpenApiCatalog Catalog() => OpenApiCatalog.FromDocument(JsonNode.Parse(Spec)!);

    [Fact]
    public void Operations_are_listed_with_upper_case_methods()
    {
        var ops = Catalog().Operations;

        Assert.Equal(4, ops.Count);
        Assert.Equal("GET", ops.Single(o => o.OperationId == "GetDocumentById").Method);
        Assert.Equal("/umbraco/management/api/v1/document/{id}", ops.Single(o => o.OperationId == "GetDocumentById").Path);
    }

    [Fact]
    public void Find_by_operationId_is_case_insensitive()
    {
        Assert.Equal("GetDocumentById", Catalog().Find("getdocumentbyid")?.OperationId);
        Assert.Null(Catalog().Find("NoSuchOperation"));
    }

    [Fact]
    public void Find_by_method_and_path_with_or_without_prefix()
    {
        // ASSUMPTION: the method part of "METHOD /path" is matched case-insensitively too.
        Assert.Equal("GetDocumentById", Catalog().Find("GET /document/{id}")?.OperationId);
        Assert.Equal("GetDocumentById", Catalog().Find("GET /umbraco/management/api/v1/document/{id}")?.OperationId);
        Assert.Equal("PostDocument", Catalog().Find("post /document")?.OperationId);
        Assert.Null(Catalog().Find("DELETE /document/{id}"));
    }

    [Fact]
    public void Search_matches_all_terms_and_filters_by_exact_tag()
    {
        var catalog = Catalog();

        Assert.Equal(["GetDocumentTypeRoot"], catalog.Search("root", null).Select(o => o.OperationId));
        Assert.Equal(["PostDocument"], catalog.Search("document creates", null).Select(o => o.OperationId)); // every term must match
        Assert.Equal(["GetDocumentById", "PostDocument"], catalog.Search(null, "document").Select(o => o.OperationId).Order());
    }

    [Fact]
    public void Parameters_merge_path_level_and_operation_level()
    {
        var op = Catalog().Find("GetDocumentById")!;

        var id = Assert.Single(op.Parameters, p => p.Name == "id");
        Assert.Equal("path", id.In);
        Assert.True(id.Required);
        var culture = Assert.Single(op.Parameters, p => p.Name == "culture");
        Assert.Equal("query", culture.In);
        Assert.False(culture.Required);
    }

    [Fact]
    public void HasBody_reflects_the_request_body()
    {
        Assert.True(Catalog().Find("PostDocument")!.HasBody);
        Assert.Equal("application/json", Catalog().Find("PostDocument")!.BodyContentType);
        Assert.False(Catalog().Find("GetDocumentById")!.HasBody);
    }

    [Fact]
    public void DescribeBody_resolves_nested_refs()
    {
        var catalog = Catalog();

        var body = catalog.DescribeBody(catalog.Find("PostDocument")!);

        Assert.NotNull(body);
        var text = body!.ToJsonString();
        Assert.Contains("\"name\"", text);
        Assert.Contains("\"parent\"", text);
        Assert.Contains("referenceId", text); // property of the $ref'd ReferenceModel inside $ref'd request model
    }

    [Fact]
    public void DescribeBody_is_null_without_a_body()
    {
        var catalog = Catalog();

        Assert.Null(catalog.DescribeBody(catalog.Find("GetDocumentById")!));
    }

    [Fact]
    public void DescribeBody_survives_self_referencing_schemas()
    {
        var catalog = Catalog();

        var body = catalog.DescribeBody(catalog.Find("PostTree")!);

        Assert.NotNull(body);
        Assert.Contains("label", body!.ToJsonString());
    }
}
