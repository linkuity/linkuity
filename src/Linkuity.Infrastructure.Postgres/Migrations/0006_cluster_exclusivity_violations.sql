-- Cluster exclusivity violations (F56).
--
-- A materialized cluster that holds more than one populated value in a field the customer
-- declared exclusive -- meaning it contains records that are, by that declaration, different
-- entities.
--
-- NOT a dissolution. The cluster still exists and is still published; cluster_dissolution_events
-- (0004) is the opposite outcome, where a component was refused and pulled apart. Keeping them
-- in separate tables is deliberate: "why did cluster X disappear" is the query that one exists to
-- answer, and nothing disappeared here.
--
-- Such a cluster is always bridged by a record MISSING the value -- that is the only way
-- transitive closure can span two values once the pair veto is in place. Every edge in the chain
-- is individually legitimate and equally supported, so there is no correct edge to drop; choosing
-- one would depend on processing order and cost the order-independence guarantee. Hence a record
-- rather than an action. The fix is at the source: populate the missing value, or correct the
-- mistyped one, and re-ingest.
--
-- The conflicting VALUES are not stored. They are customer data, and an audit row is not the
-- place to copy it; member_entity_record_ids is enough to find them.

create table cluster_exclusivity_violations (
    id                        uuid             primary key,
    project_id                uuid             not null,
    cluster_id                uuid             not null,
    member_entity_record_ids  uuid[]           not null,
    field_name                text             not null,
    ingest_batch_id           uuid             not null,
    created_at                timestamptz      not null
);

create index ix_cluster_exclusivity_violations_project_id on cluster_exclusivity_violations (project_id);

-- "Which of my clusters are inconsistent, and on what" is the query this table exists to answer,
-- and "is THIS cluster affected" is how a reader arrives from a golden record.
create index ix_cluster_exclusivity_violations_cluster_id on cluster_exclusivity_violations (cluster_id);
