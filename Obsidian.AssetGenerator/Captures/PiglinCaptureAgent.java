import java.lang.classfile.ClassFile;
import java.lang.classfile.ClassTransform;
import java.lang.classfile.instruction.InvokeInstruction;
import java.lang.constant.ClassDesc;
import java.lang.constant.MethodTypeDesc;
import java.lang.instrument.ClassFileTransformer;
import java.lang.instrument.Instrumentation;
import java.security.ProtectionDomain;

/** Optional hooks for the native entity constructor and projectile impact in the weapon and item captures. */
public final class PiglinCaptureAgent implements ClassFileTransformer {
    private static final ClassDesc HARNESS = ClassDesc.of("MobAiTickFixtures");
    private static final ClassDesc ENTITY_TYPE = ClassDesc.of("net.minecraft.world.entity.EntityType");
    private static final ClassDesc RANDOM_SOURCE = ClassDesc.of("net.minecraft.util.RandomSource");
    private static final ClassDesc PROJECTILE = ClassDesc.of("net.minecraft.world.entity.projectile.Projectile");
    private static final ClassDesc HIT_RESULT = ClassDesc.of("net.minecraft.world.phys.HitResult");
    private static boolean installed;

    public static void premain(String arguments, Instrumentation instrumentation) {
        instrumentation.addTransformer(new PiglinCaptureAgent());
        installed = true;
    }

    static boolean installed() {
        return installed;
    }

    @Override
    public byte[] transform(ClassLoader loader, String name, Class<?> existing, ProtectionDomain domain,
        byte[] bytes) {
        if ("net/minecraft/world/entity/Entity".equals(name)) {
            return transformConstructor(bytes);
        }
        if ("net/minecraft/world/entity/projectile/Projectile".equals(name)) {
            return transformImpact(bytes);
        }
        return null;
    }

    private static byte[] transformConstructor(byte[] bytes) {
        var file = ClassFile.of();
        var transform = ClassTransform.transformingMethodBodies(method -> method.methodName().equalsString("<init>"),
            (builder, element) -> {
                if (element instanceof InvokeInstruction call
                    && call.owner().asSymbol().equals(RANDOM_SOURCE)
                    && call.name().equalsString("create")
                    && call.type().equalsString("()Lnet/minecraft/util/RandomSource;")) {
                    builder.aload(1);
                    builder.invokestatic(HARNESS, "captureEntityRandom", MethodTypeDesc.of(RANDOM_SOURCE, ENTITY_TYPE));
                } else {
                    builder.with(element);
                }
            });
        return file.transformClass(file.parse(bytes), transform);
    }

    private static byte[] transformImpact(byte[] bytes) {
        var file = ClassFile.of();
        var transform = ClassTransform.transformingMethodBodies(method -> method.methodName().equalsString("onHit"),
            java.lang.classfile.CodeTransform.ofStateful(() -> new java.lang.classfile.CodeTransform() {
                @Override
                public void atStart(java.lang.classfile.CodeBuilder builder) {
                    builder.aload(0);
                    builder.aload(1);
                    var signature = MethodTypeDesc.of(java.lang.constant.ConstantDescs.CD_void,
                        PROJECTILE, HIT_RESULT);
                    builder.invokestatic(HARNESS, "captureProjectileHit", signature);
                }

                @Override
                public void accept(java.lang.classfile.CodeBuilder builder, java.lang.classfile.CodeElement element) {
                    builder.with(element);
                }
            }));
        return file.transformClass(file.parse(bytes), transform);
    }
}
