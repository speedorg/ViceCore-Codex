# Signing-key cutover

Rotation retires pass, news and directory keys together. Updated verifiers reject old signatures immediately. Players must renew passes. Disconnected cities learn revocation on receipt of the new manifest. The independent status key is separate.

## Prepare offline

Use the Release API DLL with an offline copy of the current key directory. Keep the private root and its backup separate from every API host. Use absolute paths outside source control. Run the first command only once and distribute its printed public pin through a trusted channel.

```sh
umask 077
dotnet "$API" root "$ROOT_PEM"
VICE_KEYS="$CURRENT" dotnet "$API" rotate "$ROOT_PEM" "$NEXT"
```

NEXT must be a new sibling directory. Preparation copies the master and staff material, generates three new online keys and signs the cumulative public history. Protect NEXT as a secret and back it up before activation. Securely clean up any failed partial staging directory. Never issue competing successors or copy the offline private root into NEXT.

## Activate

Stop every writer. Verify root.pub against the trusted pin. Install NEXT and set VICE_KEYS to it on each host. Keep VICE_DB and VICE_JOURNAL unchanged. On one host run the following.

```sh
dotnet "$API" activate
dotnet "$API" check
```

Restart only with the new directory. If interrupted, repeat activation with the same directory. A journal marker binds the signing history to its predecessor. Stale signers cannot operate on a newer journal. Recover even an older dump with the latest backed-up directory. The root cannot replace a missing master key.

## Verifiers

Read the keyset field from GET /v1/keyset. The route returns 404 before the first rotation. Verify with SigningHistory.Verify(trustedRoot, document, previouslySavedDocument). Save the new signed document atomically before switching. Supply the saved document again after restart. Reject failures including forks, rollbacks, repeated keys and invalid signatures. Import only Current pins with Signed.Public and replace the old gate and directory verifier together while admissions are paused. Old gate objects retain their former pins.

After suspected compromise rebuild city policy from trusted news and verified state before admitting players. This cutover does not repair forged state already accepted, rotate the offline root or guarantee freshness on first contact. GET /v1/keys remains a development convenience.
