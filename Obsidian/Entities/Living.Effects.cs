using Obsidian.API.Effects;
using Obsidian.API.Inventory;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

public partial class Living
{
    private int effectTicks;

    private void RefreshPotionEffectAttributes(int effectId)
    {
        if (effectId == (int)PotionEffect.JumpBoost - 1)
        {
            this.RefreshJumpBoostFallProtection();
        }
        else if (this is Mob mob
            && (effectId == (int)PotionEffect.Speed - 1 || effectId == (int)PotionEffect.Slowness - 1))
        {
            mob.RefreshMovementEffectModifier(effectId);
        }
    }

    private void RefreshJumpBoostFallProtection()
    {
        const int effectId = (int)PotionEffect.JumpBoost - 1;
        const string attribute = "minecraft:safe_fall_distance";
        const string modifierId = "minecraft:effect.jump_boost";

        int? ReadAmplifier() => this.activePotionEffects.TryGetValue(effectId, out var active)
            ? active.EffectData.Amplifier
            : null;

        // Modifier changes can call plugins. Recheck the effect after applying the modifier.
        var current = ReadAmplifier();
        int? applied;
        do
        {
            applied = current;
            if (applied is int amplifier)
            {
                var modifier = new EntityAttributeModifier(modifierId, amplifier + 1, AttributeOperation.Add);
                this.SetModifier(attribute, modifier);
            }
            else
            {
                this.RemoveModifier(attribute, modifierId);
            }

            current = ReadAmplifier();
        }
        while (current != applied);
    }

    /// <summary>Converts Bad Omen on a spawner's scan; an existing Trial Omen takes priority.</summary>
    internal void ConvertBadOmenForTrial()
    {
        if (this.HasPotionEffect((int)PotionEffect.TrialOmen - 1)
            || !this.ActivePotionEffects.TryGetValue((int)PotionEffect.BadOmen - 1, out var omen))
        {
            return;
        }

        var duration = 18000 * (omen.EffectData.Amplifier + 1);
        this.RemovePotionEffect((int)PotionEffect.BadOmen - 1);
        this.AddPotionEffect((int)PotionEffect.TrialOmen - 1, duration, effect:
            EntityEffectFlags.ShowParticles | EntityEffectFlags.ShowIcon);
    }

    private void PlayOmenSound(int effectId)
    {
        var name = effectId == (int)PotionEffect.BadOmen - 1 ? "bad_omen" : "trial_omen";
        if (this.Level is AbstractLevel level)
        {
            level.PacketBroadcaster.BroadcastToLevelInRange(level, this.Position, new SoundPacket
            {
                SoundLocation = "minecraft:event.mob_effect." + name,
                SoundPosition = new SoundPosition(this.Position.X, this.Position.Y, this.Position.Z),
                Category = this is IPlayer ? SoundCategory.Players : SoundCategory.Neutral,
                Volume = 1,
                Pitch = 1,
                Seed = level.NextSoundSeed()
            });
        }
    }

    private static bool IsLongerEffect(PotionEffectData incoming, PotionEffectData current) =>
        current.Duration != -1 && (incoming.Duration == -1 || incoming.Duration > current.Duration);

    private static PotionEffectData MergeEffect(PotionEffectData current, PotionEffectData incoming)
    {
        var changed = false;
        var result = current;
        if (incoming.Amplifier > current.Amplifier)
        {
            result = current with { Amplifier = incoming.Amplifier, Duration = incoming.Duration,
                HiddenEffect = IsLongerEffect(current, incoming) ? current : current.HiddenEffect };
            changed = true;
        }
        else if (IsLongerEffect(incoming, current))
        {
            if (incoming.Amplifier == current.Amplifier)
            {
                result = current with { Duration = incoming.Duration };
                changed = true;
            }
            else
            {
                result = current with { HiddenEffect = current.HiddenEffect == null ? incoming : MergeEffect(current.HiddenEffect, incoming) };
            }
        }
        return result with
        {
            Ambient = changed || !incoming.Ambient && current.Ambient ? incoming.Ambient : current.Ambient,
            ShowIcon = incoming.ShowIcon,
            ShowParticles = incoming.ShowParticles
        };
    }

    private static PotionEffectData TickEffectDuration(PotionEffectData effect) => effect with
    {
        Duration = effect.Duration == -1 ? -1 : Math.Max(0, effect.Duration - 1),
        HiddenEffect = effect.HiddenEffect is { } hidden ? TickEffectDuration(hidden) : null
    };

    private void SendActivePotionEffect(int key, PotionEffectData effect)
    {
        // The refresh callbacks may have removed the effect before the update is sent. Check the slot it was stored
        // in: saved data can promote a hidden effect whose id differs from its slot's.
        if (!this.activePotionEffects.ContainsKey(key))
        {
            return;
        }

        var packet = new UpdateMobEffectPacket(this.EntityId, effect.Id, effect.Duration)
        {
            Amplifier = effect.Amplifier,
            Flags = PotionEffectFlags(effect)
        };

        // Vanilla's ServerPlayer tells only its own client.
        if (this is IPlayer)
            this.PacketBroadcaster.QueuePacketTo(packet, ids: [this.EntityId]);
        else
            this.PacketBroadcaster.QueuePacketToLevel(this.Level, packet);
    }

    internal static EntityEffectFlags PotionEffectFlags(PotionEffectData effect) =>
        (effect.Ambient ? EntityEffectFlags.IsAmbient : EntityEffectFlags.None) |
        (effect.ShowParticles ? EntityEffectFlags.ShowParticles : EntityEffectFlags.None) |
        (effect.ShowIcon ? EntityEffectFlags.ShowIcon : EntityEffectFlags.None);

    internal static void WritePotionEffect(INbtWriter writer, PotionEffectData effect)
    {
        writer.WriteInt("id", effect.Id);
        writer.WriteInt("duration", effect.Duration);
        writer.WriteInt("amplifier", effect.Amplifier);
        writer.WriteBool("ambient", effect.Ambient);
        writer.WriteBool("show_particles", effect.ShowParticles);
        writer.WriteBool("show_icon", effect.ShowIcon);
        if (effect.HiddenEffect is { } hidden)
        {
            writer.WriteCompoundStart("hidden_effect");
            WritePotionEffect(writer, hidden);
            writer.EndCompound();
        }
    }

    private static PotionEffectData ReadPotionEffect(NbtCompound tag, int depth = 0) => new()
    {
        Id = tag.GetInt("id"),
        Duration = Math.Max(-1, tag.GetInt("duration")),
        Amplifier = Math.Clamp(tag.GetInt("amplifier"), 0, 255),
        Ambient = tag.TryGetBool("ambient", out var ambient) && ambient,
        ShowParticles = tag.TryGetBool("show_particles", out var particles) && particles,
        ShowIcon = tag.TryGetBool("show_icon", out var icon) && icon,
        HiddenEffect = depth < 255 && tag.TryGetTag<NbtCompound>("hidden_effect", out var hidden) ? ReadPotionEffect(hidden, depth + 1) : null
    };

    internal void RestorePotionEffect(NbtCompound tag)
    {
        var effect = ReadPotionEffect(tag);
        if (effect.Duration == -1 || effect.Duration > 0)
        {
            activePotionEffects[effect.Id] = new() { EffectData = effect, CurrentDuration = effect.Duration };
            this.RefreshPotionEffectAttributes(effect.Id);
            this.UpdateInvisibilityStatus(broadcast: false);
        }
    }
}
