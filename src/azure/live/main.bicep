/*
    What the live trials of `src/azure` need, in a resource group of its own. The README beside this says what an operator
    makes by hand, what it costs and how to take it away.
*/

targetScope = 'resourceGroup'

// ---- Types

@export()
type runnerConfigType = {
  image: string
  @secure()
  programUri: string
}

@export()
type tagsType = {
  *: string
}

@export()
type testerConfigType = {
  objectId: string
  principalType: ('Group' | 'ServicePrincipal' | 'User')
}

// ---- Functions

// The least that each trial needs, by the ids that every tenant has.
func roleId(name string) string => {
  keyVaultSecretsOfficer: 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
  storageBlobDataContributor: 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
  storageBlobDelegator: 'db58b8e5-c6ad-4a2a-8342-4190687cbf4a'
}[name]

// ---- Parameters

param location string = resourceGroup().location
param pageOrigins string[]
@minLength(3)
@maxLength(8)
param prefix string
param runner runnerConfigType?
param tags tagsType
param tester testerConfigType

// ---- Variables

var containerName = 'trials'
// The tester writes under one folder only, so that the trials meet a role with a condition as well.
var folder = 'private/'
var folderCondition = '((!(ActionMatches{\'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/write\'}) AND !(ActionMatches{\'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/add/action\'}) AND !(ActionMatches{\'Microsoft.Storage/storageAccounts/blobServices/containers/blobs/delete\'})) OR (@Resource[Microsoft.Storage/storageAccounts/blobServices/containers/blobs:path] StringLike \'${folder}*\'))'

// ---- Resources

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: '${prefix}idt000'
  location: location
  tags: tags
}

resource storage 'Microsoft.Storage/storageAccounts@2025-06-01' = {
  name: '${prefix}stt000'
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    accessTier: 'Hot'
    allowBlobPublicAccess: false
    // Shared Key is tried against a stand-in. A real account takes tokens alone.
    allowSharedKeyAccess: false
    defaultToOAuthAuthentication: true
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }

  resource blobs 'blobServices' = {
    name: 'default'
    properties: {
      // What a page of another origin may do, and which headers of the answer it gets to read.
      cors: {
        corsRules: [
          {
            allowedHeaders: ['authorization', 'content-type', 'if-match', 'if-none-match', 'range', 'x-ms-*']
            allowedMethods: ['DELETE', 'GET', 'HEAD', 'PUT']
            allowedOrigins: pageOrigins
            exposedHeaders: ['content-length', 'content-range', 'etag', 'last-modified', 'retry-after', 'www-authenticate', 'x-ms-*']
            maxAgeInSeconds: 3600
          }
        ]
      }
    }

    resource container 'containers' = {
      name: containerName
      properties: { publicAccess: 'None' }
    }
  }

  // A run that breaks off leaves nothing for long.
  resource lifecycle 'managementPolicies' = {
    name: 'default'
    dependsOn: [blobs]
    properties: {
      policy: {
        rules: [
          {
            enabled: true
            name: 'forget'
            type: 'Lifecycle'
            definition: {
              actions: { baseBlob: { delete: { daysAfterModificationGreaterThan: 1 } } }
              filters: { blobTypes: ['blockBlob'], prefixMatch: ['${containerName}/'] }
            }
          }
        ]
      }
    }
  }
}

resource vault 'Microsoft.KeyVault/vaults@2025-05-01' = {
  name: '${prefix}kvt000'
  location: location
  tags: tags
  properties: {
    enableRbacAuthorization: true
    enableSoftDelete: true
    // Seven days are the least, and a test vault has nothing that must outlive them.
    softDeleteRetentionInDays: 7
    sku: { family: 'A', name: 'standard' }
    tenantId: subscription().tenantId
  }
}

resource testerWrites 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storage::blobs::container.id, tester.objectId, roleId('storageBlobDataContributor'))
  scope: storage::blobs::container
  properties: {
    condition: folderCondition
    conditionVersion: '2.0'
    principalId: tester.objectId
    principalType: tester.principalType
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleId('storageBlobDataContributor'))
  }
}

// The key of a user delegation is one of the account, so this role stands there and not on the container.
resource testerDelegates 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storage.id, tester.objectId, roleId('storageBlobDelegator'))
  scope: storage
  properties: {
    principalId: tester.objectId
    principalType: tester.principalType
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleId('storageBlobDelegator'))
  }
}

resource testerKeeps 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, tester.objectId, roleId('keyVaultSecretsOfficer'))
  scope: vault
  properties: {
    principalId: tester.objectId
    principalType: tester.principalType
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleId('keyVaultSecretsOfficer'))
  }
}

// It runs the trials once as the identity and stops. Without [runner] there is none.
resource machine 'Microsoft.ContainerInstance/containerGroups@2025-09-01' = if (runner != null) {
  name: '${prefix}cit000'
  location: location
  tags: tags
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${identity.id}': {} } }
  properties: {
    osType: 'Linux'
    restartPolicy: 'Never'
    sku: 'Standard'
    containers: [
      {
        name: 'trials'
        properties: {
          image: runner!.image
          command: ['/bin/sh', '-c', 'cd /tmp && curl -fsS -o nettrials "$PROGRAM_URI" && chmod 700 nettrials && ./nettrials live /tmp']
          environmentVariables: [
            { name: 'PROGRAM_URI', secureValue: runner!.programUri }
            { name: 'PUCK_LIVE_MACHINE', value: identity.properties.clientId }
          ]
          resources: { requests: { cpu: 1, memoryInGB: 1 } }
        }
      }
    ]
  }
}

// ---- Outputs

output blobs string = storage.properties.primaryEndpoints.blob
output container string = containerName
output identityClientId string = identity.properties.clientId
output identityPrincipalId string = identity.properties.principalId
output prefix string = '${folder}trials/'
output vault string = vault.properties.vaultUri
