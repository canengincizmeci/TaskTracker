-- Run against the separate analytics database after Worker SQL 001, 002 and 003.
\set ON_ERROR_STOP on
BEGIN;
GRANT USAGE ON SCHEMA analytics TO tasktracker_analytics_target;
GRANT SELECT, INSERT ON analytics.event_receipts TO tasktracker_analytics_target;
GRANT SELECT, INSERT, DELETE ON analytics.events TO tasktracker_analytics_target;
GRANT INSERT ON analytics.event_objects TO tasktracker_analytics_target;
COMMIT;
