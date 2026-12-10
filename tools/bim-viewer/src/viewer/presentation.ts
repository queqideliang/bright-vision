import { Box3, DataTexture, DepthTexture, DirectionalLight, HemisphereLight, LinearFilter, Mesh,
  MeshPhongMaterial, OrthographicCamera, PerspectiveCamera, PlaneGeometry, Scene, ShaderMaterial,
  SRGBColorSpace, Vector2, Vector3, WebGLRenderer, WebGLRenderTarget } from 'three';

export interface DisplaySettings {
  enabled: boolean;
  quality: 'low' | 'medium' | 'high';
  shadows: boolean;
  ao: boolean;
}
export const engineering: DisplaySettings = { enabled:false, quality:'medium', shadows:false, ao:false };

// Allocated only after entering presentation mode. The AO pass samples the exact rendered depth,
// including model clipping and component visibility. No second model or normal pass is needed.
export class Presentation {
  private readonly sun = new DirectionalLight(0xfff0d7, 1.8);
  private readonly skyLight = new HemisphereLight(0xe5f3ff,0x949081,1.3);
  private readonly ground = new Mesh(new PlaneGeometry(1,1),new MeshPhongMaterial({color:0xc4c4b6,shininess:0}));
  private readonly sky: DataTexture;
  private target?: WebGLRenderTarget;
  private post?: Mesh<PlaneGeometry,ShaderMaterial>;
  private readonly postScene = new Scene();
  private readonly postCamera = new OrthographicCamera(-1,1,1,-1,0,1);

  private readonly scene:Scene;
  private readonly renderer:WebGLRenderer;
  constructor(scene: Scene, renderer: WebGLRenderer, bounds: Box3) {
    this.scene=scene; this.renderer=renderer;
    const span=Math.max(bounds.getSize(new Vector3()).length(),0.1);
    this.ground.scale.setScalar(span*4); this.ground.position.z=bounds.min.z-span*0.0006;
    this.ground.receiveShadow=true;
    const data=new Uint8Array(256*4);
    for(let i=0;i<256;i++){
      const t=i/255;
      data.set([Math.round(228-105*t),Math.round(237-55*t),Math.round(240-18*t),255],i*4);
    }
    this.sky=new DataTexture(data,1,256);
    this.sky.magFilter=LinearFilter; this.sky.colorSpace=SRGBColorSpace; this.sky.needsUpdate=true;
    scene.background=this.sky; this.sun.position.set(span,-span,span*1.6);
    Object.assign(this.sun.shadow.camera,{left:-span/2,right:span/2,top:span/2,bottom:-span/2,near:span*.1,far:span*4});
    this.sun.shadow.camera.updateProjectionMatrix();
    this.sun.shadow.normalBias=span*0.00005;
    scene.add(this.ground,this.sun,this.skyLight);
  }
  configure(settings: DisplaySettings) {
    this.sun.castShadow=this.renderer.shadowMap.enabled=settings.shadows;
    const size=settings.quality==='high'?2048:settings.quality==='medium'?1024:512;
    if(this.sun.shadow.mapSize.x!==size){this.sun.shadow.map?.dispose();this.sun.shadow.map=null;this.sun.shadow.mapSize.set(size,size);}
    if(!settings.ao){this.releasePost();return;}
    if(this.target)return;
    this.target=new WebGLRenderTarget(1,1,{depthTexture:new DepthTexture(1,1)});
    const material=new ShaderMaterial({
      uniforms:{image:{value:this.target.texture},depth:{value:this.target.depthTexture},pixel:{value:new Vector2()},logFar:{value:1}},
      depthTest:false,depthWrite:false,
      vertexShader:'varying vec2 p; void main(){ p=uv; gl_Position=vec4(position.xy,0.,1.); }',
      fragmentShader:`uniform sampler2D image,depth; uniform vec2 pixel; uniform float logFar; varying vec2 p;
        void main(){vec3 rgb=texture2D(image,p).rgb;float d=texture2D(depth,p).r;float ao=0.;
        if(d<0.999999){float center=exp2(d*logFar)-1.;
          for(int i=0;i<12;i++){float a=float(i)*2.399963;vec2 dir=vec2(cos(a),sin(a));
          float sampleDepth=texture2D(depth,p+pixel*dir*(2.+float(i)*0.7)).r;
          float diff=(center-(exp2(sampleDepth*logFar)-1.))/max(center,0.00001);
          ao+=smoothstep(0.0006,0.008,diff)*(1.-smoothstep(0.015,0.12,diff));}}
        gl_FragColor=vec4(rgb*(1.-ao/22.),1.);
        #include <colorspace_fragment>
        }`,
    });
    this.post=new Mesh(new PlaneGeometry(2,2),material);this.postScene.add(this.post);
  }
  draw(camera:PerspectiveCamera){
    if(!this.target||!this.post){this.renderer.render(this.scene,camera);return;}
    const size=this.renderer.getDrawingBufferSize(new Vector2());
    if(this.target.width!==size.x||this.target.height!==size.y)this.target.setSize(size.x,size.y);
    this.post.material.uniforms.pixel!.value.set(1/size.x,1/size.y);
    this.post.material.uniforms.logFar!.value=Math.log2(camera.far+1);
    this.renderer.setRenderTarget(this.target);this.renderer.render(this.scene,camera);
    this.renderer.setRenderTarget(null);this.renderer.render(this.postScene,this.postCamera);
  }
  private releasePost(){this.target?.dispose();this.target=undefined;
    if(this.post){this.postScene.remove(this.post);this.post.geometry.dispose();this.post.material.dispose();this.post=undefined;}}
  dispose(){this.releasePost();this.scene.remove(this.sun,this.skyLight,this.ground);
    this.scene.background=null;this.renderer.shadowMap.enabled=false;this.sun.shadow.dispose();
    this.sky.dispose();this.ground.geometry.dispose();this.ground.material.dispose();}
}
