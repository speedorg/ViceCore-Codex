create index if not exists pending_deletions on accounts(due) where due is not null;
create index if not exists retention_expiry on retained(keep_until);
create index if not exists account_sessions on sessions(account);
create index if not exists session_expiry on sessions(expires);
create index if not exists ban_priority on bans(fingerprint, until_at desc nulls first, id)
    where lifted_by is null;
