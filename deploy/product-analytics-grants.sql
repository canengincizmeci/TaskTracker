-- Least-privilege PostgreSQL roles for tasktracker_product_analytics
-- Run as PostgreSQL superuser against tasktracker_product_analytics after schema migration.

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'tt_product_analytics_worker') THEN
        CREATE ROLE tt_product_analytics_worker NOINHERIT LOGIN;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'tt_product_analytics_reader') THEN
        CREATE ROLE tt_product_analytics_reader NOINHERIT LOGIN;
    END IF;
END;
$$;

REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA product_analytics TO tt_product_analytics_worker;
GRANT USAGE ON SCHEMA product_analytics TO tt_product_analytics_reader;

-- Worker: insert/update ingestion + retention hook on raw events only (never drops/alters schema)
GRANT SELECT ON product_analytics."__EFMigrationsHistory" TO tt_product_analytics_worker;
GRANT SELECT, INSERT ON product_analytics.event_receipts TO tt_product_analytics_worker;
GRANT SELECT, INSERT, DELETE ON product_analytics.events TO tt_product_analytics_worker;
GRANT SELECT, INSERT ON product_analytics.security_audit_events TO tt_product_analytics_worker;
GRANT SELECT, INSERT, UPDATE ON product_analytics.sessions TO tt_product_analytics_worker;
GRANT SELECT, INSERT, UPDATE ON product_analytics.daily_metrics TO tt_product_analytics_worker;
GRANT SELECT, INSERT ON product_analytics.retention_runs TO tt_product_analytics_worker;

-- API Reader (Admin dashboard): strictly read-only (SELECT only, never INSERT/UPDATE/DELETE/DDL)
GRANT SELECT ON product_analytics.events TO tt_product_analytics_reader;
GRANT SELECT ON product_analytics.sessions TO tt_product_analytics_reader;
GRANT SELECT ON product_analytics.daily_metrics TO tt_product_analytics_reader;
GRANT SELECT ON product_analytics.event_receipts TO tt_product_analytics_reader;
GRANT SELECT ON product_analytics.security_audit_events TO tt_product_analytics_reader;
REVOKE INSERT, UPDATE, DELETE, TRUNCATE ON ALL TABLES IN SCHEMA product_analytics FROM tt_product_analytics_reader;
