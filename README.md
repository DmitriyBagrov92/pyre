# Pyre — explosions and fire

Cinematic explosions and fire for Unity (URP). Not sprites and not a baked flipbook: fuel burns, heats and swells the gas
round it on a grid of air on the GPU, and what you see is that gas, drawn by marching rays through it.

- **Explosions** burst out as a ball that rolls over itself, cools through orange and red into soot, and climbs.
  **Fragments** fly through the cloud and drag trails of earth behind them; the **front** of squeezed air bends the view.
- **Directed charges** throw their fire along an axis.
- **Burning ground** sends up tongues of flame wherever you say it burns; neighbouring patches make one fire.
- **A flamethrower's jet** reaches out, swings with the hand and breaks on a wall.
- Your world tells it **what is solid**: fire fills a pit and does not pass through ground.
- It is **lit by its own heat** and by the sun, and lights the scene with a few shared lamps.
- **The same blast at any frame rate**, and the same one again from the same seed.
- **No fire, no cost**: with nothing burning, nothing is computed and no pass is added.

It draws fire, and only fire. Smoke is handed on: to [Billow](https://github.com/DmitriyBagrov92/billow) by itself when that is
installed, or to whatever you give it.

MIT licence. Unity 6 (6000.0+), URP 17, compute shaders (tested on Metal, Apple silicon).

| | |
|---|---|
| ![A blast bursting out](Documentation~/images/blast.jpg) | A blast, a quarter of a second in: the ball of fire, and the fragments dragging earth through it. |
| ![The cloud it leaves](Documentation~/images/cloud.jpg) | Two thirds of a second: it has burnt down to soot and earth, lit by the sun. |
| ![A directed charge](Documentation~/images/shaped.jpg) | A directed charge (`Jet = 1`): the fire goes up its axis, the earth along the ground. |
| ![Burning ground at dusk](Documentation~/images/fire.jpg) | Burning ground at dusk, spreading outwards. |
| ![A jet of fire breaking on a wall](Documentation~/images/jet.jpg) | A flamethrower's jet breaking on a wall. |

(The demo in `Samples~`, in a bare scene, with Billow installed. Nothing is drawn in afterwards.)

## Install

Package Manager → *Add package from git URL*:

```
https://github.com/DmitriyBagrov92/pyre.git
```

Then add **Pyre Feature** to your URP renderer (Renderer asset → Add Renderer Feature). Without it the fire burns, but is
not seen. The fire is brighter than the screen: use HDR and a tone curve (URP's Tonemapping), and a little bloom.

To see it at once: Package Manager → Pyre → Samples → **Demo**, put `PyreDemo` on an empty object in an empty scene, press
Play.

## Use

```csharp
using Pyre;

// while the scene loads: make the grids and build the GPU programs, so that the first blast costs no hitch
Fire.Prepare();

// a blast with a fire ball 2 m in radius
Fire.Explode(position, Explosion.Of(2f));

// a directed one, with more fire and less earth
var charge = Explosion.Of(1.6f);
charge.Axis = Vector3.up;
charge.Jet = 1f;
charge.Fuel = 0.9f;
charge.Fragments = 30;
Fire.Explode(position, charge);

// ground that burns: call it for every patch, every frame it does
Fire.Burn(position, radius: 0.42f, intensity: 1f, smoke: 0.4f);

// a flamethrower: every frame it is on
Fire.Jet(muzzle, direction, length: 8f, stop: distanceToWhatItHits);
```

`Explosion` is plain numbers — radius, fuel, force, earth and its colour, fragments, front, light, smoke, seed. Start from
`Explosion.Of(radius)` and change what differs. `Radius = 0` gives only the light and the smoke (a blast under water).

### Tell it what is solid

```csharp
Fire.Solids = new FlatGround(0f);   // the simplest: everything under a height

public sealed class MyGround : IFireSolids
{
    public int Version => _changes;  // change it when the ground has changed
    public void Fill(NativeArray<byte> cells, Vector3 origin, Vector3Int size, float cell)
    {
        // cells[x + y * size.x + z * size.x * size.y]: 255 solid, 0 air
    }
}
```

With Billow installed and nothing set here, Pyre takes Billow's ground and wind.

### Smoke

`Fire.Smoke` is an `IFireSmoke` with one method, `Emit`. With Billow installed it is set for you. Without either, fire
burns down to its own soot and that is all.

### What it may cost

```csharp
Fire.Budget = FireBudget.Medium;   // High (the default), Medium, Low — or your own numbers
```

| | Flow grid | Burning grid | Fires at once | Steps of a ray | GPU memory, all in use |
|---|---|---|---|---|---|
| `High` | 72³ | 144³ | 3 | 150 | 176 MB |
| `Medium` | 56³ | 112³ | 2 | 110 | 66 MB |
| `Low` | 40³ | 80³ | 2 | 80 | 24 MB |

Each fire has its own box of air, made when it is first needed. A blast beyond the budget joins a fire close by or takes
over the one nearest its end. `PyreFeature.Downscale` sets the resolution the rays are marched at (2 = half each way).

## How it works

**The burning** (`Runtime/Resources/PyreFire.compute`), in fixed steps, 60 a second (at most 4 a frame):

1. carry heat, fuel and earth along the flow, on a grid twice as fine as the flow's own;
2. burn: hot fuel turns into heat, heat radiates away (the hotter, the faster), what is left is soot;
3. fragments fly on, drag the air along and leave earth in it;
4. hot gas is light, earth is heavy; put back the swirl the grid smears out; ground stops everything;
5. solve the pressure — with the swelling of what burns put into it, which is what makes a blast burst outwards;
6. work out the light in the cloud: from its own heat and from the sun.

**The picture** (`PyreFire.shader`, `PyreFeature`). Rays are marched at half resolution where a fire's box covers the
screen, skip empty air by a coarse copy of the grid, and are laid over the picture after the transparent objects.

A fire that has burnt out is noticed by reading a few bytes back from the GPU, and its box stops.

## Limits

- Fire is drawn after the transparent objects: glass and smoke in front of it do not cover it.
- Boxes do not exchange gas. Two fires in two boxes pass through each other.
- A fire's box is at most 18 m across; thin flames of a very wide fire are coarser.
- The trails of fragments are lit weakly at night.
- What it costs in milliseconds has not been measured in a built game yet; turn `Budget` and `Downscale` down first if it is
  too much.
- URP with render graph only; not the compatibility mode.
- Performance and look have been checked on Metal. Vulkan and Direct3D 12 should work, but have not been tried.

## Working on it

Clone the repository into a Unity project's `Packages` folder (`Packages/dev.pyre.fire`): it is then an embedded package,
editable, and its tests show in the Test Runner.

## Tests

48 EditMode tests (46 without Billow), a few seconds in all. They run the fire on the GPU with no scene round it and
measure it: a blast swells, rises and goes out; its size follows its radius; a directed charge goes along its axis;
flames stand up; ground and walls stop fire, and ground that opens lets it in; a jet follows the aim; the same blast at
24 and 240 frames a second, and from the same seed; a chain of blasts stays within the budget; a paused game holds its
fire still; with nothing burning not a step is computed. Each was seen to fail with the code it guards broken.

`.github/run-tests.sh` runs them in a minimal host project.
