using './main.bicep'

var programUri = readEnvironmentVariable('BICEPPARAM_PROGRAM_URI', '')

param pageOrigins = [readEnvironmentVariable('BICEPPARAM_PAGE_ORIGIN', 'http://127.0.0.1:18506')]
param prefix = readEnvironmentVariable('BICEPPARAM_PREFIX', 'puckt')
// Without the address of the program there is no machine.
param runner = empty(programUri)
  ? null
  : {
      image: 'mcr.microsoft.com/azurelinux/base/core:3.0'
      programUri: programUri
    }
param tags = {
  Application: 'Puck'
  Environment: 'Test'
  ManagedBy: 'Bicep'
}
param tester = {
  objectId: readEnvironmentVariable('BICEPPARAM_TESTER_OBJECT_ID', '')
  principalType: readEnvironmentVariable('BICEPPARAM_TESTER_PRINCIPAL_TYPE', 'User')
}
