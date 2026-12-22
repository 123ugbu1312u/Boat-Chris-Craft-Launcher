package bccl.capture;

import java.lang.instrument.ClassFileTransformer;
import java.security.ProtectionDomain;
import org.objectweb.asm.*;
import static org.objectweb.asm.Opcodes.*;

public final class Transform implements ClassFileTransformer {
    private static final String GLFW = "org/lwjgl/glfw/GLFW";
    private static final String AGENT = "bccl/capture/CaptureAgent";

    @Override public byte[] transform(ClassLoader loader, String name, Class<?> type, ProtectionDomain domain, byte[] data) {
        boolean glfw = GLFW.equals(name);
        if (!glfw && !"com/mojang/blaze3d/systems/RenderSystem".equals(name)) return null;
        try {
            Class.forName("bccl.capture.CaptureAgent", false, loader);
            ClassReader reader = new ClassReader(data);
            ClassWriter output = new ClassWriter(reader, ClassWriter.COMPUTE_MAXS);
            reader.accept(new ClassVisitor(ASM9, output) {
                @Override public MethodVisitor visitMethod(int access, String method, String desc, String signature, String[] exceptions) {
                    MethodVisitor original = super.visitMethod(access, method, desc, signature, exceptions);
                    boolean swap = glfw && method.equals("glfwSwapBuffers") && desc.equals("(J)V");
                    boolean interval = glfw && method.equals("glfwSwapInterval") && desc.equals("(I)V");
                    boolean limit = !glfw && method.equals("limitDisplayFPS") && desc.equals("(I)V");
                    if ((!swap && !interval && !limit) || (access & ACC_STATIC) == 0) return original;
                    return new MethodVisitor(ASM9, original) {
                        @Override public void visitCode() {
                            super.visitCode();
                            if (swap) {
                                visitLdcInsn(Type.getObjectType(GLFW));
                                visitVarInsn(LLOAD, 0);
                                visitMethodInsn(INVOKESTATIC, AGENT, "beforeSwap", "(Ljava/lang/Class;J)V", false);
                            } else {
                                visitVarInsn(ILOAD, 0);
                                visitMethodInsn(INVOKESTATIC, AGENT, interval ? "interval" : "limit", "(I)I", false);
                                visitVarInsn(ISTORE, 0);
                            }
                        }
                    };
                }
            }, 0);
            return output.toByteArray();
        } catch (Exception ignored) { return null; }
    }
}
