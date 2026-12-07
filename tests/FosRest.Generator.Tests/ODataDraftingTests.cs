using System.Text.Json.Nodes;
using FosRest.Engine;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Products;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Tests;

/// <summary>An OData $metadata (CSDL) drafted as the REST API it amounts to - Business Central's shape.</summary>
public class ODataDraftingTests
{
    /// <summary>
    /// Business Central in small: everything under companies, as contained navigation properties that are also entity
    /// sets; a document with lines; dimension set lines under every document; a lookup; a string key; a composite key; a
    /// bound action; writes switched off inline and in an Annotations element.
    /// </summary>
    private const string Metadata = """
        <?xml version="1.0" encoding="utf-8"?>
        <edmx:Edmx Version="4.0" xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx">
          <edmx:DataServices>
            <Schema Namespace="Microsoft.NAV" Alias="NAV" xmlns="http://docs.oasis-open.org/odata/ns/edm">
              <EntityType Name="company">
                <Key><PropertyRef Name="id" /></Key>
                <Property Name="id" Type="Edm.Guid" Nullable="false" />
                <Property Name="name" Type="Edm.String" />
                <NavigationProperty Name="customers" Type="Collection(NAV.customer)" ContainsTarget="true" />
                <NavigationProperty Name="salesOrders" Type="Collection(Microsoft.NAV.salesOrder)" ContainsTarget="true" />
                <NavigationProperty Name="countriesRegions" Type="Collection(Microsoft.NAV.countryRegion)" ContainsTarget="true" />
                <NavigationProperty Name="dimensionSetLines" Type="Collection(Microsoft.NAV.dimensionSetLine)" ContainsTarget="true" />
                <NavigationProperty Name="customerSales" Type="Collection(Microsoft.NAV.customerSale)" ContainsTarget="true" />
              </EntityType>
              <EntityType Name="customer">
                <Key><PropertyRef Name="id" /></Key>
                <Property Name="id" Type="Edm.Guid" Nullable="false" />
                <Property Name="number" Type="Edm.String" />
                <Property Name="displayName" Type="Edm.String" />
                <Property Name="balanceDue" Type="Edm.Decimal" />
                <Property Name="blocked" Type="Microsoft.NAV.blocked" />
                <Property Name="lastModifiedDateTime" Type="Edm.DateTimeOffset">
                  <Annotation Term="Org.OData.Core.V1.Computed" Bool="true" />
                </Property>
                <Property Name="image" Type="Edm.Stream" />
                <NavigationProperty Name="currency" Type="Microsoft.NAV.currency" ContainsTarget="true" />
                <NavigationProperty Name="dimensionSetLines" Type="Collection(Microsoft.NAV.dimensionSetLine)" ContainsTarget="true" />
              </EntityType>
              <EntityType Name="salesOrder">
                <Key><PropertyRef Name="id" /></Key>
                <Property Name="id" Type="Edm.Guid" Nullable="false" />
                <Property Name="number" Type="Edm.String" />
                <NavigationProperty Name="salesOrderLines" Type="Collection(Microsoft.NAV.salesOrderLine)" ContainsTarget="true" />
                <NavigationProperty Name="dimensionSetLines" Type="Collection(Microsoft.NAV.dimensionSetLine)" ContainsTarget="true" />
              </EntityType>
              <EntityType Name="salesOrderLine">
                <Key><PropertyRef Name="id" /></Key>
                <Property Name="id" Type="Edm.Guid" Nullable="false" />
                <Property Name="quantity" Type="Edm.Decimal" />
              </EntityType>
              <EntityType Name="countryRegion">
                <Key><PropertyRef Name="code" /></Key>
                <Property Name="code" Type="Edm.String" Nullable="false" />
                <Property Name="displayName" Type="Edm.String" />
              </EntityType>
              <EntityType Name="dimensionSetLine">
                <Key><PropertyRef Name="id" /></Key>
                <Property Name="id" Type="Edm.Guid" Nullable="false" />
              </EntityType>
              <EntityType Name="currency">
                <Key><PropertyRef Name="id" /></Key>
                <Property Name="id" Type="Edm.Guid" Nullable="false" />
              </EntityType>
              <EntityType Name="customerSale">
                <Key><PropertyRef Name="customerId" /><PropertyRef Name="name" /></Key>
                <Property Name="customerId" Type="Edm.Guid" Nullable="false" />
                <Property Name="name" Type="Edm.String" Nullable="false" />
              </EntityType>
              <EnumType Name="blocked"><Member Name="_x0020_" Value="0" /><Member Name="Ship" Value="1" /><Member Name="All" Value="2" /></EnumType>
              <Action Name="post" IsBound="true"><Parameter Name="bindingParameter" Type="Microsoft.NAV.salesOrder" /></Action>
              <EntityContainer Name="NAV">
                <EntitySet Name="companies" EntityType="Microsoft.NAV.company">
                  <Annotation Term="Org.OData.Capabilities.V1.InsertRestrictions"><Record><PropertyValue Property="Insertable" Bool="false" /></Record></Annotation>
                  <Annotation Term="Org.OData.Capabilities.V1.UpdateRestrictions"><Record><PropertyValue Property="Updatable" Bool="false" /></Record></Annotation>
                  <Annotation Term="Org.OData.Capabilities.V1.DeleteRestrictions"><Record><PropertyValue Property="Deletable" Bool="false" /></Record></Annotation>
                </EntitySet>
                <EntitySet Name="customers" EntityType="Microsoft.NAV.customer" />
                <EntitySet Name="salesOrders" EntityType="Microsoft.NAV.salesOrder" />
                <EntitySet Name="countriesRegions" EntityType="Microsoft.NAV.countryRegion">
                  <Annotation Term="Org.OData.Capabilities.V1.InsertRestrictions"><Record><PropertyValue Property="Insertable" Bool="false" /></Record></Annotation>
                  <Annotation Term="Org.OData.Capabilities.V1.UpdateRestrictions"><Record><PropertyValue Property="Updatable" Bool="false" /></Record></Annotation>
                  <Annotation Term="Org.OData.Capabilities.V1.DeleteRestrictions"><Record><PropertyValue Property="Deletable" Bool="false" /></Record></Annotation>
                </EntitySet>
                <EntitySet Name="dimensionSetLines" EntityType="Microsoft.NAV.dimensionSetLine" />
                <EntitySet Name="customerSales" EntityType="Microsoft.NAV.customerSale" />
              </EntityContainer>
              <Annotations Target="NAV.NAV/salesOrders">
                <Annotation Term="Org.OData.Capabilities.V1.DeleteRestrictions"><Record><PropertyValue Property="Deletable" Bool="false" /></Record></Annotation>
              </Annotations>
            </Schema>
          </edmx:DataServices>
        </edmx:Edmx>
        """;

    private static async Task<List<ResourceConfig>> Draft()
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "api.xml"), Metadata);
            var product = new ProductDefinition
            {
                Name = "Bc",
                Engine = new EngineReference("Bc", new EngineConfig { Name = "Bc", BaseUrl = "https://bc.test/{TenantId}/{Environment}/api" }),
                Sources =
                [
                    new SourceDefinition
                    {
                        Kind = SourceKind.SwaggerTopLevel, Spec = "api.xml", BasePath = "/v2.0", Convention = CrudConvention.Rest, ServerUrl = ServerUrlMode.PathOnly,
                        QueryParameters = QueryStyles.OData, NestedResources = true, OperationCmdlets = true, LocationPrefixes = ["/companies/{companyId}"],
                        Module = "Fos.Bc", Noun = "{Engine}{Parent}{Singular}",
                    },
                ],
            };
            var result = await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog() });
            Assert.Empty(result.DraftFailures);
            return result.Modules["Fos.Bc"];
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task Company_scoped_sets_become_resources_with_odata_keys_and_the_writes_the_annotations_allow()
    {
        var configs = await Draft();
        var resources = configs.Where(c => c.Operation is null).ToDictionary(c => c.Noun);

        Assert.Equal(["BcCompany", "BcCountryRegion", "BcCustomer", "BcCustomerSale", "BcDimensionSetLine", "BcSalesOrder", "BcSalesOrderLine"], resources.Keys.Order());

        var customer = resources["BcCustomer"];
        Assert.Equal("/v2.0/companies({CompanyId})/customers({CustomerId})", customer.ResourcePathTemplate);
        Assert.Equal("/v2.0/companies({CompanyId})/customers", customer.ListPathTemplate);
        Assert.Equal(["Get", "New", "Set", "Remove"], customer.Verbs);
        Assert.Equal(QueryStyles.OData, customer.QueryStyle);
        // The GUID key is the server's, a computed property and a stream aren't settable.
        Assert.Equal(["number", "displayName", "balanceDue", "blocked"], customer.Properties.Select(p => p.JsonName));

        Assert.Equal(["Get"], resources["BcCompany"].Verbs);
        Assert.Equal("/v2.0/companies({CompanyId})", resources["BcCompany"].ResourcePathTemplate);
        // A string key is quoted; the read-only set's entity type names the resource (countriesRegions is countryRegion).
        Assert.Equal("/v2.0/companies({CompanyId})/countriesRegions('{Code}')", resources["BcCountryRegion"].ResourcePathTemplate);
        Assert.Equal(["Get"], resources["BcCountryRegion"].Verbs);
        // Deletable false in an Annotations element.
        Assert.Equal(["Get", "New", "Set"], resources["BcSalesOrder"].Verbs);
        // A document's lines are below it; dimension set lines, under every document, only at the company.
        Assert.Equal("/v2.0/companies({CompanyId})/salesOrders({SalesOrderId})/salesOrderLines({SalesOrderLineId})", resources["BcSalesOrderLine"].ResourcePathTemplate);
        Assert.Equal("/v2.0/companies({CompanyId})/dimensionSetLines", resources["BcDimensionSetLine"].ListPathTemplate);
        // A key of two properties: a list only.
        Assert.True(resources["BcCustomerSale"].IsListOnly);
        Assert.Equal("/v2.0/companies({CompanyId})/customerSales", resources["BcCustomerSale"].ListPathTemplate);
    }

    [Fact]
    public async Task A_bound_action_is_a_post_to_its_item_by_its_qualified_name()
    {
        var configs = await Draft();
        // The other is a list-only resource's POST: customerSales has a key of two properties.
        Assert.Equal(["BcCustomerSale", "BcSalesOrderPost"], configs.Where(c => c.Operation is not null).Select(c => c.Noun).Order());
        var post = configs.Single(c => c.Noun == "BcSalesOrderPost");

        Assert.Equal("POST", post.Operation!.Method);
        Assert.Equal("/v2.0/companies({CompanyId})/salesOrders({SalesOrderId})/Microsoft.NAV.post", post.Operation.PathTemplate);
    }

    [Fact]
    public void Paths_are_written_odata_s_way_composite_keys_named()
    {
        var odata = new JsonObject
        {
            ["keys"] = new JsonObject
            {
                ["CustomersV3"] = new JsonArray(new JsonObject { ["name"] = "dataAreaId", ["quoted"] = true }, new JsonObject { ["name"] = "CustomerAccount", ["quoted"] = true }),
                ["companies"] = new JsonArray(new JsonObject { ["name"] = "id", ["quoted"] = false }),
            },
            ["actions"] = new JsonObject { ["post"] = "Microsoft.NAV.post" },
        };

        Assert.Equal("/data/CustomersV3(dataAreaId='{DataAreaId}',CustomerAccount='{CustomerAccount}')", ODataSpec.ToODataPath("/data/CustomersV3/{DataAreaId}/{CustomerAccount}", odata));
        Assert.Equal("/v2.0/companies({CompanyId})/Microsoft.NAV.post", ODataSpec.ToODataPath("/v2.0/companies/{CompanyId}/post", odata));
        Assert.Equal("/v2.0/companies", ODataSpec.ToODataPath("/v2.0/companies", odata));
    }

    [Fact]
    public void A_csdl_document_is_told_from_openapi()
    {
        Assert.True(ODataSpec.IsCsdl("﻿" + Metadata));
        Assert.False(ODataSpec.IsCsdl("""{ "swagger": "2.0" }"""));
        Assert.False(ODataSpec.IsCsdl("openapi: 3.0.0"));
    }
}
