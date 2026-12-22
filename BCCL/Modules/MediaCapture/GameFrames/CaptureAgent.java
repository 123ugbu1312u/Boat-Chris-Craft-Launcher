package bccl.capture;

import java.lang.instrument.*;
import java.net.*;
import java.nio.*;
import java.nio.channels.FileChannel;
import java.nio.file.*;
import java.util.function.LongConsumer;

public final class CaptureAgent {
    private static ByteBuffer control;
    private static String file;
    private static LongConsumer reader;
    private static int session;
    private static int swapInterval;
    private static long lastHeartbeat, lastContact;
    private static boolean changingInterval;

    private static URL section(String name) throws Exception {
        return new URL("jar:" + CaptureAgent.class.getProtectionDomain().getCodeSource().getLocation() + "!/" + name + "/");
    }

    public static void premain(String path, Instrumentation instrumentation) {
        try (FileChannel channel = FileChannel.open(Path.of(path), StandardOpenOption.READ, StandardOpenOption.WRITE)) {
            file = path;
            control = channel.map(FileChannel.MapMode.READ_WRITE, 0, 64).order(ByteOrder.LITTLE_ENDIAN);
            // Keep the recorder's ASM separate from the loader and mod versions.
            var loader = new URLClassLoader(new URL[]{ section("transform") }, ClassLoader.getPlatformClassLoader());
            instrumentation.addTransformer((ClassFileTransformer)loader.loadClass("bccl.capture.Transform").getConstructor().newInstance());
        } catch (Throwable error) {
            System.err.println("BCCL capture unavailable: " + error);
        }
    }

    public static int limit(int fps) { return reader == null ? fps : Integer.MAX_VALUE; }

    public static int interval(int value) {
        if (changingInterval) return value;
        swapInterval = value;
        return reader == null ? value : 0;
    }

    private static void setInterval(Class<?> glfw, int value) throws Exception {
        changingInterval = true;
        try { glfw.getMethod("glfwSwapInterval", int.class).invoke(null, value); }
        finally { changingInterval = false; }
    }

    public static void beforeSwap(Class<?> glfw, long window) {
        if (control == null) return;
        int current = control.getInt(0);
        if (current == 0 && reader == null) return;
        try {
            if (reader != null) {
                long heartbeat = control.getLong(24);
                if (heartbeat != lastHeartbeat) {
                    lastHeartbeat = heartbeat;
                    lastContact = System.nanoTime();
                }
                if (current == session && System.nanoTime() - lastContact < 3_000_000_000L) {
                    reader.accept(window);
                    return;
                }
                stop(glfw);
            }
            if (current == 0 || current == session) return;
            var loader = glfw.getClassLoader();
            long handle = (long)Class.forName("org.lwjgl.glfw.GLFWNativeWin32", true, loader)
                    .getMethod("glfwGetWin32Window", long.class).invoke(null, window);
            if (handle != control.getLong(16)) return;
            session = current;
            try (var tap = new URLClassLoader(new URL[]{section("render")}, loader)) {
                reader = (LongConsumer)tap.loadClass("bccl.capture.FrameTap")
                        .getConstructor(String.class, ByteBuffer.class, long.class)
                        .newInstance(file + "." + session, control, window);
            }
            lastContact = System.nanoTime();
            setInterval(glfw, 0);
            control.putInt(32, 1);
        } catch (Throwable error) {
            session = current;
            control.putInt(32, -1);
            System.err.println("BCCL frame capture: " + (error.getCause() == null ? error : error.getCause()));
            stop(glfw);
        }
    }

    private static void stop(Class<?> glfw) {
        var active = reader;
        reader = null;
        if (active == null) return;
        try { ((AutoCloseable)active).close(); } catch (Throwable ignored) { }
        try { setInterval(glfw, swapInterval); } catch (Throwable ignored) { }
    }
}
