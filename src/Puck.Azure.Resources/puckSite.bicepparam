using './puckSite.bicep'

// The names that main.bicepparam gives the same resources.
var prefix = 'bytrc'

param containerName = 'puck-site'
param frontDoorName = '${prefix}fdp000'
param hostNames = ['puck.byteterrace.com', 'byteterrace.com', 'www.byteterrace.com']
param storageAccountName = '${prefix}stp001'
