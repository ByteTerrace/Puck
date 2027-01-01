using './puckSite.bicep'

// The names that main.bicepparam gives the same resources.
var prefix = 'bytrc'

param containerName = 'puck-site'
param frontDoorName = '${prefix}fdp000'
param hostName = 'puck.byteterrace.com'
param storageAccountName = '${prefix}stp001'
