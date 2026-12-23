# Changelog

## 0.1.0

First release.

- `Fire.Explode`, `Fire.Burn`, `Fire.Jet`: explosions, burning ground and a flamethrower's jet, simulated as burning gas on
  the GPU and drawn by marching rays (`PyreFeature`).
- Fragments with trails of earth, the blast's front that bends the view, light from a shared pool of lamps.
- `IFireSolids` (what is solid), `IFireSmoke` (where smoke goes); both joined to Billow by themselves when it is installed.
- `FireBudget`: what fire may cost, three presets.
- A demo in `Samples~`, 48 tests.
