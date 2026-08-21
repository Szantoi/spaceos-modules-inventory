using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SpaceOS.Modules.Inventory.Infrastructure.Persistence;

#nullable disable

namespace SpaceOS.Modules.Inventory.Infrastructure.Migrations;

/// <summary>
/// STAB-RLS-WORKER-BYPASS: creates the narrowly scoped cross-tenant routines
/// required after the inventory worker is changed to NOBYPASSRLS in the
/// separately approved production role-change runbook.
/// </summary>
[DbContext(typeof(InventoryDbContext))]
[Migration("20260727000007_AddWorkerSecurityDefinerProcedures")]
public partial class AddWorkerSecurityDefinerProcedures : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- SECURITY DEFINER functions must not be owned by a FORCE-RLS table owner.
            -- This NOLOGIN role can bypass RLS only while executing the routines below;
            -- it has no membership and no client can authenticate as it.
            DO $$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'spaceos_inventory_routine_owner') THEN
                    CREATE ROLE spaceos_inventory_routine_owner NOLOGIN NOINHERIT
                        NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION BYPASSRLS;
                ELSE
                    ALTER ROLE spaceos_inventory_routine_owner NOLOGIN NOINHERIT
                        NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION BYPASSRLS;
                END IF;
                EXECUTE format('GRANT spaceos_inventory_routine_owner TO %I', current_user);
            END $$;

            GRANT USAGE, CREATE ON SCHEMA spaceos_inventory TO spaceos_inventory_routine_owner;
            GRANT SELECT, UPDATE ON spaceos_inventory."Reservations" TO spaceos_inventory_routine_owner;
            GRANT SELECT, UPDATE ON spaceos_inventory."InventoryReorderOutboxes" TO spaceos_inventory_routine_owner;

            -- The outbox is tenant data as well. Its former absence of an RLS policy made
            -- direct access unsafe once the worker loses BYPASSRLS.
            ALTER TABLE spaceos_inventory."InventoryReorderOutboxes" ENABLE ROW LEVEL SECURITY;
            ALTER TABLE spaceos_inventory."InventoryReorderOutboxes" FORCE ROW LEVEL SECURITY;
            DROP POLICY IF EXISTS inventory_reorder_outbox_tenant_isolation ON spaceos_inventory."InventoryReorderOutboxes";
            CREATE POLICY inventory_reorder_outbox_tenant_isolation
                ON spaceos_inventory."InventoryReorderOutboxes"
                USING ("TenantId" = NULLIF(current_setting('app.current_tenant_id', true), '')::uuid)
                WITH CHECK ("TenantId" = NULLIF(current_setting('app.current_tenant_id', true), '')::uuid);

            -- Only the routine owner may update a reservation without a request tenant GUC.
            -- The tenant identifier itself remains immutable in that exceptional path.
            CREATE OR REPLACE FUNCTION spaceos_inventory.fn_enforce_reservation_tenant()
            RETURNS TRIGGER LANGUAGE plpgsql AS $$
            BEGIN
                IF NULLIF(current_setting('app.current_tenant_id', true), '') IS NULL THEN
                    IF current_user <> 'spaceos_inventory_routine_owner' THEN
                        RAISE EXCEPTION 'Tenant context is required for Reservations writes';
                    END IF;
                    IF TG_OP = 'UPDATE' AND NEW."TenantId" <> OLD."TenantId" THEN
                        RAISE EXCEPTION 'Routine owner may not change Reservations.TenantId';
                    END IF;
                    RETURN NEW;
                END IF;
                IF NEW."TenantId" IS NULL OR NEW."TenantId" <> current_setting('app.current_tenant_id', true)::uuid THEN
                    RAISE EXCEPTION 'Tenant mismatch on Reservations: expected % got %',
                        current_setting('app.current_tenant_id', true), NEW."TenantId";
                END IF;
                RETURN NEW;
            END;
            $$;

            CREATE OR REPLACE FUNCTION spaceos_inventory.cleanup_expired_reservations(p_batch_size integer)
            RETURNS integer
            LANGUAGE plpgsql SECURITY DEFINER
            SET search_path = pg_catalog, spaceos_inventory, pg_temp
            AS $$
            DECLARE v_updated_count integer;
            BEGIN
                IF p_batch_size IS NULL OR p_batch_size < 1 OR p_batch_size > 500 THEN
                    RAISE EXCEPTION 'p_batch_size must be between 1 and 500';
                END IF;
                WITH expired AS (
                    SELECT "Id" FROM spaceos_inventory."Reservations"
                    WHERE "Status" = 0 AND "ExpiresAt" < now()
                    ORDER BY "ExpiresAt", "Id" FOR UPDATE SKIP LOCKED LIMIT p_batch_size
                )
                UPDATE spaceos_inventory."Reservations" r SET "Status" = 2
                FROM expired e WHERE r."Id" = e."Id";
                GET DIAGNOSTICS v_updated_count = ROW_COUNT;
                RETURN v_updated_count;
            END;
            $$;

            CREATE OR REPLACE FUNCTION spaceos_inventory.claim_reorder_outbox_batch(p_lease_duration_seconds integer, p_limit integer)
            RETURNS TABLE ("Id" uuid, "TenantId" uuid, "Payload" text, "Status" character varying(20),
                "CreatedAt" timestamp with time zone, "NextAttemptAt" timestamp with time zone,
                "LeaseUntil" timestamp with time zone, "AttemptCount" integer, "LastError" character varying(2000))
            LANGUAGE plpgsql SECURITY DEFINER
            SET search_path = pg_catalog, spaceos_inventory, pg_temp
            AS $$
            BEGIN
                IF p_lease_duration_seconds IS NULL OR p_lease_duration_seconds < 1 OR p_lease_duration_seconds > 3600 THEN
                    RAISE EXCEPTION 'p_lease_duration_seconds must be between 1 and 3600';
                END IF;
                IF p_limit IS NULL OR p_limit < 1 OR p_limit > 100 THEN
                    RAISE EXCEPTION 'p_limit must be between 1 and 100';
                END IF;
                RETURN QUERY WITH batch AS (
                    SELECT o."Id" FROM spaceos_inventory."InventoryReorderOutboxes" o
                    WHERE (o."Status" = 'Pending' AND o."NextAttemptAt" <= now())
                       OR (o."Status" = 'InFlight' AND o."LeaseUntil" < now())
                    ORDER BY o."NextAttemptAt", o."Id" FOR UPDATE SKIP LOCKED LIMIT p_limit
                )
                UPDATE spaceos_inventory."InventoryReorderOutboxes" o
                SET "Status" = 'InFlight', "LeaseUntil" = now() + make_interval(secs => p_lease_duration_seconds),
                    "AttemptCount" = o."AttemptCount" + 1
                FROM batch b WHERE o."Id" = b."Id"
                RETURNING o."Id", o."TenantId", o."Payload", o."Status", o."CreatedAt", o."NextAttemptAt", o."LeaseUntil", o."AttemptCount", o."LastError";
            END;
            $$;

            CREATE OR REPLACE FUNCTION spaceos_inventory.complete_reorder_outbox(p_id uuid)
            RETURNS void LANGUAGE plpgsql SECURITY DEFINER
            SET search_path = pg_catalog, spaceos_inventory, pg_temp
            AS $$
            BEGIN
                UPDATE spaceos_inventory."InventoryReorderOutboxes"
                SET "Status" = 'Completed', "LeaseUntil" = NULL
                WHERE "Id" = p_id AND "Status" = 'InFlight';
                IF NOT FOUND THEN RAISE EXCEPTION 'Cannot complete unclaimed reorder outbox %', p_id; END IF;
            END;
            $$;

            CREATE OR REPLACE FUNCTION spaceos_inventory.fail_reorder_outbox(p_id uuid, p_error text)
            RETURNS void LANGUAGE plpgsql SECURITY DEFINER
            SET search_path = pg_catalog, spaceos_inventory, pg_temp
            AS $$
            BEGIN
                UPDATE spaceos_inventory."InventoryReorderOutboxes"
                SET "Status" = 'Failed', "LeaseUntil" = NULL, "LastError" = left(coalesce(p_error, ''), 2000)
                WHERE "Id" = p_id AND "Status" = 'InFlight';
                IF NOT FOUND THEN RAISE EXCEPTION 'Cannot fail unclaimed reorder outbox %', p_id; END IF;
            END;
            $$;

            CREATE OR REPLACE FUNCTION spaceos_inventory.retry_reorder_outbox(p_id uuid, p_next_attempt_at timestamptz, p_error text)
            RETURNS void LANGUAGE plpgsql SECURITY DEFINER
            SET search_path = pg_catalog, spaceos_inventory, pg_temp
            AS $$
            BEGIN
                IF p_next_attempt_at IS NULL THEN RAISE EXCEPTION 'p_next_attempt_at is required'; END IF;
                UPDATE spaceos_inventory."InventoryReorderOutboxes"
                SET "Status" = 'Pending', "LeaseUntil" = NULL, "NextAttemptAt" = p_next_attempt_at,
                    "LastError" = left(coalesce(p_error, ''), 2000)
                WHERE "Id" = p_id AND "Status" = 'InFlight';
                IF NOT FOUND THEN RAISE EXCEPTION 'Cannot retry unclaimed reorder outbox %', p_id; END IF;
            END;
            $$;

            ALTER FUNCTION spaceos_inventory.cleanup_expired_reservations(integer) OWNER TO spaceos_inventory_routine_owner;
            ALTER FUNCTION spaceos_inventory.claim_reorder_outbox_batch(integer, integer) OWNER TO spaceos_inventory_routine_owner;
            ALTER FUNCTION spaceos_inventory.complete_reorder_outbox(uuid) OWNER TO spaceos_inventory_routine_owner;
            ALTER FUNCTION spaceos_inventory.fail_reorder_outbox(uuid, text) OWNER TO spaceos_inventory_routine_owner;
            ALTER FUNCTION spaceos_inventory.retry_reorder_outbox(uuid, timestamptz, text) OWNER TO spaceos_inventory_routine_owner;
            REVOKE ALL ON FUNCTION spaceos_inventory.cleanup_expired_reservations(integer) FROM PUBLIC;
            REVOKE ALL ON FUNCTION spaceos_inventory.claim_reorder_outbox_batch(integer, integer) FROM PUBLIC;
            REVOKE ALL ON FUNCTION spaceos_inventory.complete_reorder_outbox(uuid) FROM PUBLIC;
            REVOKE ALL ON FUNCTION spaceos_inventory.fail_reorder_outbox(uuid, text) FROM PUBLIC;
            REVOKE ALL ON FUNCTION spaceos_inventory.retry_reorder_outbox(uuid, timestamptz, text) FROM PUBLIC;
            REVOKE ALL ON spaceos_inventory."Reservations", spaceos_inventory."ReservationItems", spaceos_inventory."InventoryReorderOutboxes" FROM spaceos_inventory_worker;
            GRANT USAGE ON SCHEMA spaceos_inventory TO spaceos_inventory_worker;
            GRANT EXECUTE ON FUNCTION spaceos_inventory.cleanup_expired_reservations(integer) TO spaceos_inventory_worker;
            GRANT EXECUTE ON FUNCTION spaceos_inventory.claim_reorder_outbox_batch(integer, integer) TO spaceos_inventory_worker;
            GRANT EXECUTE ON FUNCTION spaceos_inventory.complete_reorder_outbox(uuid) TO spaceos_inventory_worker;
            GRANT EXECUTE ON FUNCTION spaceos_inventory.fail_reorder_outbox(uuid, text) TO spaceos_inventory_worker;
            GRANT EXECUTE ON FUNCTION spaceos_inventory.retry_reorder_outbox(uuid, timestamptz, text) TO spaceos_inventory_worker;
            REVOKE CREATE ON SCHEMA spaceos_inventory FROM spaceos_inventory_routine_owner;
            DO $$
            BEGIN
                EXECUTE format('REVOKE spaceos_inventory_routine_owner FROM %I', current_user);
            END $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            REVOKE ALL ON FUNCTION spaceos_inventory.retry_reorder_outbox(uuid, timestamptz, text) FROM spaceos_inventory_worker;
            REVOKE ALL ON FUNCTION spaceos_inventory.fail_reorder_outbox(uuid, text) FROM spaceos_inventory_worker;
            REVOKE ALL ON FUNCTION spaceos_inventory.complete_reorder_outbox(uuid) FROM spaceos_inventory_worker;
            REVOKE ALL ON FUNCTION spaceos_inventory.claim_reorder_outbox_batch(integer, integer) FROM spaceos_inventory_worker;
            REVOKE ALL ON FUNCTION spaceos_inventory.cleanup_expired_reservations(integer) FROM spaceos_inventory_worker;
            DROP FUNCTION IF EXISTS spaceos_inventory.retry_reorder_outbox(uuid, timestamptz, text);
            DROP FUNCTION IF EXISTS spaceos_inventory.fail_reorder_outbox(uuid, text);
            DROP FUNCTION IF EXISTS spaceos_inventory.complete_reorder_outbox(uuid);
            DROP FUNCTION IF EXISTS spaceos_inventory.claim_reorder_outbox_batch(integer, integer);
            DROP FUNCTION IF EXISTS spaceos_inventory.cleanup_expired_reservations(integer);
            """);
    }
}
