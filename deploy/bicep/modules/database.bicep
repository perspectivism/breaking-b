// PostgreSQL flexible server (INF-01, SEC-11, DB-06): private access in its own subnet, Entra sign-in only, the
// extensions the migrations create, and the migrate identity as the only administrator. The migrate Job creates
// every other sign-in (Logins).

param name string
param location string
param tags object
param skuName string
@allowed(['Burstable', 'GeneralPurpose', 'MemoryOptimized'])
param skuTier string
@description('Never below what the server has: storage grows by itself and cannot shrink.')
param storageGiB int
@description('Zone-redundant standby (ADR 0019); needs a General Purpose or Memory Optimized server.')
param zoneRedundant bool
param subnetId string
param privateDnsZoneId string
param migratePrincipalId string
param migrateName string
@description('Microsoft Defender for Cloud threat protection on the server (SEC-15); billed separately.')
param defender bool
@description('pgaudit records schema and role changes in the server logs, kept 7 days for download (SEC-15).')
param auditLogs bool
@description('The day and UTC time of Azure\'s monthly maintenance, which restarts the server: the cluster\'s own. Left out, Azure picks a night.')
param updateDay string
param updateTime string

resource server 'Microsoft.DBforPostgreSQL/flexibleServers@2025-08-01' = {
  name: 'psql-${name}'
  location: location
  tags: tags
  sku: { name: skuName, tier: skuTier }
  properties: {
    version: '18'
    authConfig: { activeDirectoryAuth: 'Enabled', passwordAuth: 'Disabled', tenantId: tenant().tenantId }
    network: {
      delegatedSubnetResourceId: subnetId
      privateDnsZoneArmResourceId: privateDnsZoneId
      publicNetworkAccess: 'Disabled'
    }
    storage: { storageSizeGB: storageGiB, autoGrow: 'Enabled' }
    // Seven days bounds how long removed CPT content and deleted jobs stay in backups (docs/specification/operations.md).
    backup: { backupRetentionDays: 7, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: zoneRedundant ? 'ZoneRedundant' : 'Disabled' }
    // One hour (Microsoft Learn: concepts-maintenance, retrieved 2027-01-02). Days count from Sunday, which is 0.
    maintenanceWindow: {
      customWindow: 'Enabled'
      dayOfWeek: indexOf(['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'], updateDay)
      startHour: int(split(updateTime, ':')[0])
      startMinute: int(split(updateTime, ':')[1])
    }
  }
}

resource extensions 'Microsoft.DBforPostgreSQL/flexibleServers/configurations@2025-08-01' = {
  parent: server
  name: 'azure.extensions'
  properties: { value: auditLogs ? 'btree_gist,pg_trgm,pgaudit,vector' : 'btree_gist,pg_trgm,vector', source: 'user-override' }
}

// Audit logging (SEC-15; Microsoft Learn: security-audit, how-to-load-libraries, how-to-configure-server-logs, retrieved
// 2026-12-11). PostgreSQL 18's default preload list plus pgaudit; the setting is static, so deploy.sh restarts the server
// when it is pending. Only DDL and role statements: never the data the application writes. Server parameters change
// one at a time. The preload list and log download are written whether audit logging is on or off: an incremental
// deployment leaves a setting it no longer declares as it was, so turning audit logging off must set them back.
resource preload 'Microsoft.DBforPostgreSQL/flexibleServers/configurations@2025-08-01' = {
  parent: server
  name: 'shared_preload_libraries'
  properties: { value: auditLogs ? 'pg_cron,pg_stat_statements,pgaudit' : 'pg_cron,pg_stat_statements', source: 'user-override' }
  dependsOn: [extensions]
}

resource auditClasses 'Microsoft.DBforPostgreSQL/flexibleServers/configurations@2025-08-01' = if (auditLogs) {
  parent: server
  name: 'pgaudit.log'
  properties: { value: 'ddl,role', source: 'user-override' }
  dependsOn: [preload]
}

resource logDownload 'Microsoft.DBforPostgreSQL/flexibleServers/configurations@2025-08-01' = {
  parent: server
  name: 'logfiles.download_enable'
  properties: { value: auditLogs ? 'on' : 'off', source: 'user-override' }
  dependsOn: [preload, auditClasses]
}

resource logRetention 'Microsoft.DBforPostgreSQL/flexibleServers/configurations@2025-08-01' = if (auditLogs) {
  parent: server
  name: 'logfiles.retention_days'
  properties: { value: '7', source: 'user-override' }
  dependsOn: [logDownload]
}

// Written on and off, for the same reason, and last: the server takes one change at a time.
resource threatProtection 'Microsoft.DBforPostgreSQL/flexibleServers/advancedThreatProtectionSettings@2026-10-01' = {
  parent: server
  name: 'Default'
  properties: { state: defender ? 'Enabled' : 'Disabled' }
  dependsOn: [database]
}

resource admin 'Microsoft.DBforPostgreSQL/flexibleServers/administrators@2025-08-01' = {
  parent: server
  name: migratePrincipalId
  properties: { principalName: migrateName, principalType: 'ServicePrincipal', tenantId: tenant().tenantId }
  // logDownload too: with audit logging off, logRetention is not deployed and orders nothing.
  dependsOn: [logDownload, logRetention]
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2025-08-01' = {
  parent: server
  name: 'breakingb'
  properties: { charset: 'UTF8', collation: 'en_US.utf8' }
  dependsOn: [admin]
}

output id string = server.id
output host string = server.properties.fullyQualifiedDomainName
output databaseName string = database.name
