package bccl.capture;

import java.nio.*;
import java.nio.channels.FileChannel;
import java.nio.file.*;
import java.util.function.LongConsumer;
import static org.lwjgl.glfw.GLFW.*;
import static org.lwjgl.opengl.GL43.*;

public final class FrameTap implements LongConsumer, AutoCloseable {
    private final ByteBuffer control, ring;
    private final int width, height, slots, stride;
    private final long window;
    private final int[] w = new int[1], h = new int[1];
    private int texture, program, output, pending, produced;
    private long last, nextSample;
    private static final String KERNEL = """
        #version 430
        layout(local_size_x=16,local_size_y=8) in;
        layout(binding=0) uniform sampler2D frame;
        layout(std430,binding=0) buffer Output { uint data[]; };
        uniform ivec2 size;
        vec3 rgb(ivec2 pos) {
            if (size == textureSize(frame,0))
                return texelFetch(frame,ivec2(pos.x,size.y-1-pos.y),0).rgb;
            vec2 original = textureSize(frame,0);
            vec2 fit = original * min(size.x/original.x,size.y/original.y);
            vec2 uv = (pos+vec2(0.5)-0.5*(size-fit))/fit;
            if(any(lessThan(uv,vec2(0)))||any(greaterThan(uv,vec2(1)))) return vec3(0);
            return textureLod(frame,vec2(uv.x,1.0-uv.y),0).rgb;
        }
        uint luma(vec3 color) {
            return uint(16.5+219.0*dot(color,vec3(.2126,.7152,.0722)));
        }
        uint uv(vec3 color) {
            return uint(128.5+224.0*dot(color,vec3(-.114572,-.385428,.5))) |
                   (uint(128.5+224.0*dot(color,vec3(.5,-.454153,-.045847)))<<8);
        }
        void main() {
            ivec2 p=ivec2(gl_GlobalInvocationID.xy)*ivec2(4,2);
            if(p.x>=size.x||p.y>=size.y) return;
            uint top=0, bottom=0, chroma=0;
            vec3 sum=vec3(0);
            for(int i=0;i<4;i++) {
                vec3 a=rgb(p+ivec2(i,0)), b=rgb(p+ivec2(i,1));
                top|=luma(a)<<(8*i);
                bottom|=luma(b)<<(8*i);
                sum+=a+b;
                if(i==1||i==3) { chroma|=uv(sum*.25)<<((i-1)*8); sum=vec3(0); }
            }
            int pitch=size.x/4;
            data[p.y*pitch+p.x/4]=top;
            data[(p.y+1)*pitch+p.x/4]=bottom;
            data[(size.y+p.y/2)*pitch+p.x/4]=chroma;
        }
        """;

    public FrameTap(String path, ByteBuffer control, long window) throws Exception {
        if (org.lwjgl.opengl.GL.getCapabilities().glDispatchCompute == 0) throw new UnsupportedOperationException("OpenGL 4.3");
        this.control = control;
        this.window = window;
        width = control.getInt(4);
        height = control.getInt(8);
        slots = control.getInt(12);
        stride = width*height*3/2+8;
        try (var channel = FileChannel.open(Path.of(path), StandardOpenOption.READ, StandardOpenOption.WRITE)) {
            ring = channel.map(FileChannel.MapMode.READ_WRITE, 0, channel.size()).order(ByteOrder.LITTLE_ENDIAN);
        }
        int shader = glCreateShader(GL_COMPUTE_SHADER);
        try {
            glShaderSource(shader,KERNEL);
            glCompileShader(shader);
            if (glGetShaderi(shader,GL_COMPILE_STATUS)==0) throw new IllegalStateException(glGetShaderInfoLog(shader));
            program=glCreateProgram();
            glAttachShader(program,shader);
            glLinkProgram(program);
            if (glGetProgrami(program,GL_LINK_STATUS)==0) throw new IllegalStateException(glGetProgramInfoLog(program));
            glProgramUniform2i(program,glGetUniformLocation(program,"size"),width,height);
            texture=glGenTextures();
            output=glGenBuffers();
            pending=glGenBuffers();
            int old=glGetInteger(GL_SHADER_STORAGE_BUFFER_BINDING);
            glBindBuffer(GL_SHADER_STORAGE_BUFFER,pending);
            glBufferData(GL_SHADER_STORAGE_BUFFER,stride-8,GL_STREAM_READ);
            glBindBuffer(GL_SHADER_STORAGE_BUFFER,output);
            glBufferData(GL_SHADER_STORAGE_BUFFER,stride-8,GL_STREAM_READ);
            glBindBuffer(GL_SHADER_STORAGE_BUFFER,old);
        } catch(Throwable error) { close(); throw error; }
        finally { glDeleteShader(shader); }
    }

    @Override public void accept(long handle) {
        if (window!=handle || control.getInt(36)!=0 || produced-control.getInt(44)>=slots) return;
        long now=System.nanoTime();
        // Sample at twice the output rate, carrying late swaps into the next deadline.
        if (now<nextSample) return;
        nextSample=Math.max(nextSample+1_000_000L,now+500_000L);
        int oldWidth=w[0], oldHeight=h[0];
        glfwGetFramebufferSize(window,w,h);
        if (w[0]==0 || h[0]==0) return;
        if (w[0]<width || h[0]<height) {
            control.putInt(32,-2);
            return;
        }
        int active=glGetInteger(GL_ACTIVE_TEXTURE);
        glActiveTexture(GL_TEXTURE0);
        int tex=glGetInteger(GL_TEXTURE_BINDING_2D);
        int sampler=glGetIntegeri(GL_SAMPLER_BINDING,0);
        int framebuffer=glGetInteger(GL_READ_FRAMEBUFFER_BINDING);
        int previous=glGetInteger(GL_CURRENT_PROGRAM);
        int buffer=glGetInteger(GL_SHADER_STORAGE_BUFFER_BINDING);
        int binding=glGetIntegeri(GL_SHADER_STORAGE_BUFFER_BINDING,0);
        glBindFramebuffer(GL_READ_FRAMEBUFFER,0);
        int read=glGetInteger(GL_READ_BUFFER);
        try {
            glBindTexture(GL_TEXTURE_2D,texture);
            glBindSampler(0,0);
            if (w[0]!=oldWidth || h[0]!=oldHeight) {
                glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_MIN_FILTER,GL_LINEAR);
                glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_MAG_FILTER,GL_LINEAR);
                glTexImage2D(GL_TEXTURE_2D,0,GL_RGBA8,w[0],h[0],0,GL_RGBA,GL_UNSIGNED_BYTE,(ByteBuffer)null);
            }
            glReadBuffer(GL_BACK);
            glCopyTexSubImage2D(GL_TEXTURE_2D,0,0,0,0,0,w[0],h[0]);
            glUseProgram(program);
            glBindBufferBase(GL_SHADER_STORAGE_BUFFER,0,output);
            glDispatchCompute((width+63)/64,(height+15)/16,1);
            glMemoryBarrier(GL_BUFFER_UPDATE_BARRIER_BIT);
            // Read the preceding dispatch while the GPU processes this frame.
            if (last!=0) {
                glBindBuffer(GL_SHADER_STORAGE_BUFFER,pending);
                int start=(produced%slots)*stride;
                ring.clear().putLong(start,last).position(start+8).limit(start+stride);
                glGetBufferSubData(GL_SHADER_STORAGE_BUFFER,0,ring);
                java.lang.invoke.VarHandle.releaseFence();
                control.putInt(40,++produced);
            }
            int next=pending;
            pending=output;
            output=next;
            last=now;
        } finally {
            glBindBufferBase(GL_SHADER_STORAGE_BUFFER,0,binding);
            glBindBuffer(GL_SHADER_STORAGE_BUFFER,buffer);
            glUseProgram(previous);
            glReadBuffer(read);
            glBindFramebuffer(GL_READ_FRAMEBUFFER,framebuffer);
            glBindSampler(0,sampler);
            glBindTexture(GL_TEXTURE_2D,tex);
            glActiveTexture(active);
        }
    }

    @Override public void close() {
        glDeleteBuffers(pending);
        glDeleteBuffers(output);
        glDeleteTextures(texture);
        glDeleteProgram(program);
    }
}
