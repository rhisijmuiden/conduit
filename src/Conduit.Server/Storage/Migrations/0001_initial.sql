-- Folders, hosts and settings only. There is no column for a password or key, and the checks below refuse one
-- inside the settings.

create function has_no_secret(settings jsonb) returns boolean
    language sql immutable
    return not jsonb_path_exists(settings, '$.**.inline')
       and not jsonb_path_exists(settings, '$.**.password')
       and not jsonb_path_exists(settings, '$.**.privateKeyPem')
       and not jsonb_path_exists(settings, '$.**.passphrase');

-- One row, or none before the first import.
create table metadata (
    only_row    boolean primary key default true check (only_row),
    document_id uuid    not null,
    revision    bigint  not null
);

create table folders (
    id         uuid primary key,
    parent_id  uuid references folders (id) on delete cascade,
    sort_order integer not null,
    name       text    not null,
    settings   jsonb   not null check (has_no_secret(settings))
);
create unique index folders_one_root on folders ((true)) where parent_id is null;
create index folders_parent on folders (parent_id);

create table hosts (
    id         uuid primary key,
    folder_id  uuid    not null references folders (id) on delete cascade,
    sort_order integer not null,
    name       text    not null,
    settings   jsonb   not null check (has_no_secret(settings))
);
create index hosts_folder on hosts (folder_id);

-- Names of accounts. Everyone keeps the password on their own PC.
create table accounts (
    id         uuid primary key,
    sort_order integer not null,
    name       text    not null,
    kind       text check (kind in ('Windows', 'Ssh')),
    username   text,
    domain     text
);

create table known_hosts (
    sort_order  integer primary key,
    host        text    not null,
    port        integer not null,
    key_type    text    not null,
    fingerprint text    not null,
    added_utc   timestamptz
);

create table folder_access (
    folder_id uuid not null references folders (id) on delete cascade,
    group_id  uuid not null,
    level     text not null check (level in ('Connect', 'Edit', 'Manage')),
    primary key (folder_id, group_id)
);
