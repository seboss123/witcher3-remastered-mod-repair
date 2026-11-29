# Remastered 5.x script API fixes

These are patterns found while repairing a real mod set. Apply only to the active/winning script for a given relative path.

## `GetHeldSwordEntity`

Old mods often declared:

```witcherscript
public function GetHeldSwordEntity() : CItemEntity
{
  return thePlayer.GetInventory().GetItemEntityUnsafe( swordItem );
}
```

Remastered declares `CWitcherSword`. Align the return type and cast:

```witcherscript
public function GetHeldSwordEntity() : CWitcherSword
{
  return (CWitcherSword)thePlayer.GetInventory().GetItemEntityUnsafe( swordItem );
}
```

## `CInputManager.SetNextContext`

Removed in 5.x. If no current equivalent exists, remove only the incompatible statement. Do not replace it blindly.

## `GetBlockedAbilityCooldown`

Removed from actors. Replace old cooldown-sensitive logic with the current vanilla equivalent, e.g. vanilla `Crippling Shot` filtering and random block.

## Main menu signatures

Remastered uses one-argument calls for `RequestNewGame`, `StartNewGamePlus`, `InitStandaloneDLCLoading`, and one-argument `GetFailedModList`. `WasEverModdedSave` is now `IsModdedSave`.

## Name literals

`'*'` is not a valid `name` literal in 5.x. Remove wildcard-name branches that compare a `name` to `'*'`.

## Verification

After any patch:

```powershell
python scripts/verify_active_scripts.py <game_dir> <merger_dir>
```

Require `success: true` and zero errors.
