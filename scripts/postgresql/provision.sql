\set ON_ERROR_STOP on

DO $preflight$
BEGIN
    IF EXISTS (SELECT FROM pg_database WHERE datname IN ('inventory_dev', 'inventory_test'))
        OR EXISTS (SELECT FROM pg_roles WHERE rolname IN (
            'inventory_app', 'inventory_migrator', 'inventory_test_app', 'inventory_test_migrator')) THEN
        RAISE EXCEPTION 'An InventoryAPI database or role already exists. Inspect it before provisioning.';
    END IF;
END;
$preflight$;

SET password_encryption TO 'scram-sha-256';
BEGIN;
CREATE ROLE inventory_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
CREATE ROLE inventory_migrator LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
CREATE ROLE inventory_test_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
CREATE ROLE inventory_test_migrator LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
\password inventory_app
\password inventory_migrator
\password inventory_test_app
\password inventory_test_migrator
COMMIT;

CREATE DATABASE inventory_dev TEMPLATE template0;
REVOKE ALL ON DATABASE inventory_dev FROM PUBLIC;
GRANT CONNECT ON DATABASE inventory_dev TO inventory_app, inventory_migrator;
\connect inventory_dev
REVOKE ALL ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA inventory AUTHORIZATION inventory_migrator;
CREATE SCHEMA inventory_migrations AUTHORIZATION inventory_migrator;
GRANT USAGE ON SCHEMA inventory TO inventory_app;

CREATE DATABASE inventory_test TEMPLATE template0;
REVOKE ALL ON DATABASE inventory_test FROM PUBLIC;
GRANT CONNECT ON DATABASE inventory_test TO inventory_test_app, inventory_test_migrator;
\connect inventory_test
REVOKE ALL ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA inventory AUTHORIZATION inventory_test_migrator;
CREATE SCHEMA inventory_migrations AUTHORIZATION inventory_test_migrator;
GRANT USAGE ON SCHEMA inventory TO inventory_test_app;
