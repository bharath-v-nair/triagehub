// Example values. No password stands in a file: each one comes from the environment of the person who runs the command.
using 'main.bicep'

param stage = 'base'
param imageTag = 'put-the-commit-id-here'
param alertEmail = 'operator@example.org'
param monthlyBudget = 150
param budgetStart = '2027-01-01'

param databaseAdminPassword = readEnvironmentVariable('TH_DB_ADMIN_PASSWORD')
param ownerPassword = readEnvironmentVariable('TH_DB_OWNER_PASSWORD')
param appPassword = readEnvironmentVariable('TH_DB_APP_PASSWORD')
param systemPassword = readEnvironmentVariable('TH_DB_SYSTEM_PASSWORD')
param analystPassword = readEnvironmentVariable('TH_DB_ANALYST_PASSWORD')
