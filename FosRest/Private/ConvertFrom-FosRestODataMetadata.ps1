function ConvertFrom-FosRestODataMetadata {
    <#
    .SYNOPSIS
        Internal: parses an OData v4 $metadata document (CSDL/XML) into entity types and entity
        sets, the OData equivalent of what Get-FosRestOpenApiTopLevelPaths/
        Get-FosRestOpenApiSchemaBlock extract from an OpenAPI YAML spec.
    .DESCRIPTION
        Uses local-name()-based XPath so it doesn't care which CSDL namespace URI/prefix the
        service happens to use. Not Microsoft- or Business-Central-specific — this is standard
        OData v4 CSDL shape (EntityType/Property/Key, EntityContainer/EntitySet).

        CRUD support per EntitySet is read from Org.OData.Capabilities.V1 annotations
        (InsertRestrictions/UpdateRestrictions/DeleteRestrictions) when present; a set is assumed
        Insertable/Updatable/Deletable=$true by default, matching the OData v4 spec's own
        "capability exists unless explicitly restricted" convention.
    .PARAMETER MetadataXml
        The raw $metadata document text (see Resolve-FosRestODataMetadata).
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [string]$MetadataXml
    )

    [xml]$xmlDoc = $MetadataXml

    $entityTypes = @{}
    foreach ($et in $xmlDoc.SelectNodes("//*[local-name()='EntityType']")) {
        $name = $et.GetAttribute('Name')
        $keyNode = $et.SelectSingleNode("*[local-name()='Key']/*[local-name()='PropertyRef']")
        $keyProperty = if ($keyNode) { $keyNode.GetAttribute('Name') } else { $null }

        $properties = foreach ($p in $et.SelectNodes("*[local-name()='Property']")) {
            [PSCustomObject]@{
                Name     = $p.GetAttribute('Name')
                Type     = $p.GetAttribute('Type')
                Nullable = $p.GetAttribute('Nullable')
            }
        }

        $entityTypes[$name] = [PSCustomObject]@{
            Name        = $name
            KeyProperty = $keyProperty
            Properties  = @($properties)
        }
    }

    $entitySets = foreach ($es in $xmlDoc.SelectNodes("//*[local-name()='EntityContainer']/*[local-name()='EntitySet']")) {
        $name = $es.GetAttribute('Name')
        $entityTypeName = ($es.GetAttribute('EntityType') -split '\.')[-1]

        $insertable = $true
        $updatable = $true
        $deletable = $true
        foreach ($ann in $es.SelectNodes("*[local-name()='Annotation']")) {
            $term = $ann.GetAttribute('Term')
            if ($term -match 'InsertRestrictions') {
                $val = $ann.SelectSingleNode(".//*[local-name()='PropertyValue'][@Property='Insertable']")
                if ($val -and $val.GetAttribute('Bool') -eq 'false') { $insertable = $false }
            }
            elseif ($term -match 'UpdateRestrictions') {
                $val = $ann.SelectSingleNode(".//*[local-name()='PropertyValue'][@Property='Updatable']")
                if ($val -and $val.GetAttribute('Bool') -eq 'false') { $updatable = $false }
            }
            elseif ($term -match 'DeleteRestrictions') {
                $val = $ann.SelectSingleNode(".//*[local-name()='PropertyValue'][@Property='Deletable']")
                if ($val -and $val.GetAttribute('Bool') -eq 'false') { $deletable = $false }
            }
        }

        [PSCustomObject]@{
            Name           = $name
            EntityTypeName = $entityTypeName
            Insertable     = $insertable
            Updatable      = $updatable
            Deletable      = $deletable
        }
    }

    return [PSCustomObject]@{
        EntityTypes = $entityTypes
        EntitySets  = @($entitySets)
    }
}
