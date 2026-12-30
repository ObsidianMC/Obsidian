import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.Comparator;
import java.util.TreeMap;
import net.minecraft.SharedConstants;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.world.level.block.Block;
import net.minecraft.world.level.block.state.BlockState;

final class PoiTypesDumper {
    static void dump(Path output) throws IOException {
        var registry = BuiltInRegistries.POINT_OF_INTEREST_TYPE;
        var types = new JsonArray();
        for (var type : registry.stream().sorted(Comparator.comparingInt(registry::getId)).toList()) {
            var states = new JsonArray();
            // The POI's state set has no stable iteration order.
            type.matchingStates().stream().sorted(Comparator.comparingInt(Block::getId))
                .map(PoiTypesDumper::state).forEach(states::add);

            var entry = new JsonObject();
            entry.addProperty("id", registry.getKey(type).toString());
            entry.addProperty("index", registry.getId(type));
            entry.addProperty("max_tickets", type.maxTickets());
            entry.addProperty("valid_range", type.validRange());
            entry.add("states", states);
            types.add(entry);
        }

        var data = new JsonObject();
        data.addProperty("version", SharedConstants.getCurrentVersion().name());
        data.add("types", types);
        var gson = new GsonBuilder().setPrettyPrinting().disableHtmlEscaping().create();
        Files.writeString(output, gson.toJson(data) + "\n");
    }

    private static JsonObject state(BlockState state) {
        var values = new TreeMap<String, String>();
        state.getValues().forEach(value -> values.put(value.property().getName(), value.valueName()));

        var properties = new JsonObject();
        values.forEach(properties::addProperty);

        var entry = new JsonObject();
        entry.addProperty("id", BuiltInRegistries.BLOCK.getKey(state.getBlock()).toString());
        entry.add("properties", properties);
        return entry;
    }
}
