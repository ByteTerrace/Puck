// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
// Types
// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
@export()
type frontDoorRuleType = {
  actions: resourceInput<'Microsoft.Cdn/profiles/ruleSets/rules@2025-04-15'>.properties.actions
  conditions: resourceInput<'Microsoft.Cdn/profiles/ruleSets/rules@2025-04-15'>.properties.conditions
  matchProcessingBehavior: 'Continue' | 'Stop'
  name: string
  order: int
}

// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
// Functions
// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
func forHosts(hostNames string[]) frontDoorRuleType.conditions[*] => {
  name: 'HostName'
  parameters: {
    matchValues: hostNames
    negateCondition: false
    operator: 'Equal'
    transforms: ['Lowercase']
    typeName: 'DeliveryRuleHostNameConditionParameters'
  }
}
func header(name string, value string) frontDoorRuleType.actions[*] => {
  name: 'ModifyResponseHeader'
  parameters: {
    headerAction: 'Overwrite'
    headerName: name
    typeName: 'DeliveryRuleHeaderActionParameters'
    value: value
  }
}
func rewrite(destination string, keepsPath bool) frontDoorRuleType.actions[*] => {
  name: 'UrlRewrite'
  parameters: {
    destination: destination
    preserveUnmatchedPath: keepsPath
    sourcePattern: '/'
    typeName: 'DeliveryRuleUrlRewriteActionParameters'
  }
}
/*
    The rules of the website at its host names of the shared `portal` route. They stand before that route's own rule
    set and end it, so no rule of the old website reaches these host names, and no other host name meets these rules.

    What the website asks of its server is in src/site/README.md of its own branch. No file name is listed here: a name
    with or without an ending is the blob of that name, and a missing one is the 404 of the storage account.
    Front Door takes at most five actions in one rule.
*/
@export()
func puckSiteRules(containerName string, hostNames string[]) frontDoorRuleType[] => [
  {
    // Threads of a page share memory only behind the first two.
    actions: [
      header('Cross-Origin-Opener-Policy', 'same-origin')
      header('Cross-Origin-Embedder-Policy', 'require-corp')
      header('Cross-Origin-Resource-Policy', 'same-origin')
      header('X-Content-Type-Options', 'nosniff')
      header('Strict-Transport-Security', 'max-age=31536000; includeSubDomains; preload')
    ]
    conditions: [forHosts(hostNames)]
    matchProcessingBehavior: 'Continue'
    name: 'PuckSiteIsolation'
    order: 0
  }
  {
    // The files of one build belong together and keep their names from build to build, so the edge holds none of them
    // and a browser asks for each again, which costs an unchanged file a 304. Leaving the cache configuration out is
    // what turns the edge cache off.
    actions: [
      {
        name: 'RouteConfigurationOverride'
        parameters: {
          originGroupOverride: null
          typeName: 'DeliveryRuleRouteConfigurationOverrideActionParameters'
        }
      }
      header('Cache-Control', 'no-cache')
      header('Referrer-Policy', 'strict-origin-when-cross-origin')
      header('X-Frame-Options', 'SAMEORIGIN')
    ]
    conditions: [forHosts(hostNames)]
    matchProcessingBehavior: 'Continue'
    name: 'PuckSiteDelivery'
    order: 1
  }
  {
    actions: [rewrite('/${containerName}/public/index.html', false)]
    conditions: [
      forHosts(hostNames)
      {
        // The path without its first slash has no character: the address without a path.
        name: 'UrlPath'
        parameters: {
          matchValues: ['[^\\/]']
          negateCondition: true
          operator: 'RegEx'
          transforms: []
          typeName: 'DeliveryRuleUrlPathMatchConditionParameters'
        }
      }
    ]
    matchProcessingBehavior: 'Stop'
    name: 'PuckSiteFirstPage'
    order: 2
  }
  {
    // Front Door's identity reads `public/` of every container that is not a system container
    // (frontDoorPublicContentReadCondition), so the folder has that name and needs no further grant.
    actions: [rewrite('/${containerName}/public/', true)]
    conditions: [forHosts(hostNames)]
    matchProcessingBehavior: 'Stop'
    name: 'PuckSiteFiles'
    order: 3
  }
]

// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
// Parameters
// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
@description('The container that holds the website, and nothing else.')
param containerName string
@description('The Front Door profile whose `portal` route carries the host names.')
param frontDoorName string
@description('The host names that show the website.')
param hostNames string[]
@description('Who may write the website: whoever deploys this, unless another is named.')
param publisher { objectId: string, principalType: 'ServicePrincipal' | 'User' } = {
  objectId: deployer().objectId
  principalType: 'User'
}
@description('The public storage account, which is the origin of the `portal` route.')
param storageAccountName string

// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
// Variables
// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
var contributor = roleDefinitions('Storage Blob Data Contributor')

// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
// Resources
// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
resource container 'Microsoft.Storage/storageAccounts/blobServices/containers@2025-06-01' = {
  name: '${storageAccountName}/default/${containerName}'
  properties: {
    publicAccess: 'None'
  }
}
resource container_publisher 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(container.id, publisher.objectId, contributor.id)
  properties: {
    description: 'Publishes the Puck website.'
    principalId: publisher.objectId
    principalType: publisher.principalType
    roleDefinitionId: contributor.id
  }
  scope: container
}
resource frontDoor 'Microsoft.Cdn/profiles@2025-04-15' existing = {
  name: frontDoorName
}
// Deploying the rule set shows it to nobody: it counts once the route names it.
resource ruleSet 'Microsoft.Cdn/profiles/ruleSets@2025-04-15' = {
  name: 'puckSite'
  parent: frontDoor
}
resource ruleSet_rules 'Microsoft.Cdn/profiles/ruleSets/rules@2025-04-15' = [
  for rule in puckSiteRules(containerName, hostNames): {
    name: rule.name
    parent: ruleSet
    properties: {
      actions: rule.actions
      conditions: rule.conditions
      matchProcessingBehavior: rule.matchProcessingBehavior
      order: rule.order
    }
  }
]

// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
// Outputs
// ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~
output containerUrl string = 'https://${storageAccountName}.blob.${environment().suffixes.storage}/${containerName}'
output hostNames string[] = hostNames
output routeId string = resourceId('Microsoft.Cdn/profiles/afdEndpoints/routes', frontDoorName, 'default', 'portal')
output ruleSetId string = ruleSet.id
