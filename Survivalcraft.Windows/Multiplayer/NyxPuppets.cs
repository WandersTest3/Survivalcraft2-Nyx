using Engine;
using Engine.Graphics;
using Engine.Media;
using Game;

namespace Nyx
{
    public class RemotePlayer
    {
        public const byte FlagCrouch = 1;
        public const byte FlagFlying = 2;
        public const byte FlagSleeping = 4;
        public const byte FlagHidden = 8;

        public int Id;
        public string Name;
        public string Skin = "";
        public PlayerClass Class = PlayerClass.Male;
        public Vector3 Position;
        public Vector3 TargetPosition;
        public float Yaw;
        public float TargetYaw;
        public float Pitch;
        public byte Flags = FlagHidden;
        public bool HasState;
        public float WalkPhase;
        public float WalkAmount;
        public float Crouch;
        public double LastStateTime;

        public bool Visible => HasState && (Flags & FlagHidden) == 0;

        public void Update(float dt)
        {
            if (!HasState) return;
            var previous = Position;
            float k = MathUtils.Min(1f, dt * 12f);
            if (Vector3.DistanceSquared(Position, TargetPosition) > 64f) Position = TargetPosition;
            else Position = Vector3.Lerp(Position, TargetPosition, k);
            float delta = MathUtils.NormalizeAngle(TargetYaw - Yaw);
            Yaw = MathUtils.NormalizeAngle(Yaw + delta * k);
            float speed = dt > 0f ? Vector2.Distance(previous.XZ, Position.XZ) / dt : 0f;
            float target = (Flags & (FlagFlying | FlagSleeping)) != 0 ? 0f : MathUtils.Saturate(speed / 2f);
            WalkAmount = MathUtils.Lerp(WalkAmount, target, MathUtils.Min(1f, dt * 8f));
            WalkPhase = (float)MathUtils.Remainder(WalkPhase + speed * dt * 0.35f, 1f);
            Crouch = MathUtils.Lerp(Crouch, (Flags & FlagCrouch) != 0 ? 1f : 0f, MathUtils.Min(1f, dt * 10f));
        }
    }

    public class NyxPuppetRenderer
    {
        readonly Dictionary<string, Texture2D> m_textures = new Dictionary<string, Texture2D>();
        readonly List<Texture2D> m_owned = new List<Texture2D>();
        Matrix?[] m_boneTransforms = new Matrix?[16];
        Matrix[] m_absolute = new Matrix[16];

        public void Dispose()
        {
            foreach (var t in m_owned) t.Dispose();
            m_owned.Clear();
            m_textures.Clear();
        }

        Texture2D GetTexture(RemotePlayer remote)
        {
            string name = remote.Skin;
            bool available = !string.IsNullOrEmpty(name) && (CharacterSkinsManager.IsBuiltIn(name) || CharacterSkinsManager.CharacterSkinsNames.Contains(name));
            if (!available) name = remote.Class == PlayerClass.Female ? "$Female1" : "$Male1";
            if (m_textures.TryGetValue(name, out var texture)) return texture;
            try
            {
                texture = CharacterSkinsManager.LoadTexture(name);
                if (!CharacterSkinsManager.IsBuiltIn(name)) m_owned.Add(texture);
            }
            catch (Exception e)
            {
                Log.Warning("Nyx: skin indisponível " + name + ": " + e.Message);
                texture = ContentManager.Get<Texture2D>("Textures/Creatures/HumanMale1");
            }
            m_textures[name] = texture;
            return texture;
        }

        public void Draw(SubsystemModelsRenderer renderer, Camera camera, IEnumerable<RemotePlayer> remotes)
        {
            ModelShader shader = SubsystemModelsRenderer.ShaderAlphaTested ?? renderer.m_shaderAlphaTested;
            if (shader == null) return;
            var sky = renderer.m_subsystemSky;
            bool prepared = false;
            foreach (var remote in remotes)
            {
                if (!remote.Visible) continue;
                Vector3 toRemote = remote.Position - camera.ViewPosition;
                if (toRemote.LengthSquared() > MathUtils.Sqr(sky.VisibilityRange)) continue;
                if (!camera.ViewFrustum.Intersection(new BoundingSphere(remote.Position + new Vector3(0f, 0.9f, 0f), 1.5f))) continue;
                Model model;
                try
                {
                    model = CharacterSkinsManager.GetPlayerModel(remote.Class);
                }
                catch
                {
                    continue;
                }
                int count = model.Bones.Count;
                if (count > shader.Transforms.World.Length) continue;
                if (!prepared)
                {
                    PrepareShader(shader, renderer, camera);
                    Display.DepthStencilState = DepthStencilState.Default;
                    Display.RasterizerState = RasterizerState.CullNoneScissor;
                    Display.BlendState = BlendState.Opaque;
                    prepared = true;
                }
                Pose(model, remote, camera);
                float light = LightingManager.CalculateSmoothLight(renderer.m_subsystemTerrain, remote.Position + new Vector3(0f, 1.7f, 0f)) ?? 1f;
                shader.InstancesCount = count;
                shader.MaterialColor = Vector4.One;
                shader.EmissionColor = Vector4.Zero;
                shader.AmbientLightColor = new Vector3(LightingManager.LightAmbient * light);
                shader.DiffuseLightColor1 = new Vector3(light);
                shader.DiffuseLightColor2 = new Vector3(light);
                shader.Texture = GetTexture(remote);
                Array.Copy(m_absolute, shader.Transforms.World, count);
                var drawOrders = Enumerable.Range(0, model.Meshes.Count).ToArray();
                var data = InstancedModelsManager.GetInstancedModelData(model, drawOrders);
                Display.DrawIndexed(PrimitiveType.TriangleList, shader, data.VertexBuffer, data.IndexBuffer, 0, data.IndexBuffer.IndicesCount);
            }
            QueueNames(renderer, camera, remotes);
        }

        static void PrepareShader(ModelShader shader, SubsystemModelsRenderer renderer, Camera camera)
        {
            var sky = renderer.m_subsystemSky;
            shader.LightDirection1 = -Vector3.TransformNormal(LightingManager.DirectionToLight1, camera.ViewMatrix);
            shader.LightDirection2 = -Vector3.TransformNormal(LightingManager.DirectionToLight2, camera.ViewMatrix);
            shader.FogColor = new Vector3(sky.ViewFogColor);
            shader.FogBottomTopDensity = new Vector3(sky.ViewFogBottom - camera.ViewPosition.Y, sky.ViewFogTop - camera.ViewPosition.Y, sky.ViewFogDensity);
            shader.HazeStartDensity = new Vector2(sky.ViewHazeStart, sky.ViewHazeDensity);
            shader.FogYMultiplier = sky.VisibilityRangeYMultiplier;
            shader.WorldUp = Vector3.TransformNormal(Vector3.UnitY, camera.ViewMatrix);
            shader.Transforms.View = Matrix.Identity;
            shader.Transforms.Projection = camera.ProjectionMatrix;
            shader.SamplerState = SamplerState.PointClamp;
            shader.AlphaThreshold = 0f;
        }

        void Pose(Model model, RemotePlayer remote, Camera camera)
        {
            int count = model.Bones.Count;
            if (m_boneTransforms.Length < count)
            {
                m_boneTransforms = new Matrix?[count];
                m_absolute = new Matrix[count];
            }
            Array.Clear(m_boneTransforms, 0, m_boneTransforms.Length);
            var body = model.FindBone("Body", false);
            var head = model.FindBone("Head", false);
            var leg1 = model.FindBone("Leg1", false);
            var leg2 = model.FindBone("Leg2", false);
            var hand1 = model.FindBone("Hand1", false);
            var hand2 = model.FindBone("Hand2", false);
            float swing = MathF.Sin(MathF.PI * 2f * remote.WalkPhase) * remote.WalkAmount;
            float legs = 0.5f * swing;
            float arms = 0.5f * swing;
            if ((remote.Flags & RemotePlayer.FlagFlying) != 0)
            {
                legs = 0f;
                arms = 0f;
            }
            float f = MathUtils.Sigmoid(remote.Crouch, 4f);
            var position = remote.Position;
            if ((remote.Flags & RemotePlayer.FlagSleeping) != 0)
            {
                if (body != null) m_boneTransforms[body.Index] = Matrix.CreateFromYawPitchRoll(remote.Yaw, MathF.PI / 2f, 0f) * Matrix.CreateTranslation(position + new Vector3(0f, 0.2f, 0f));
            }
            else
            {
                var bodyPos = new Vector3(position.X, position.Y - MathUtils.Lerp(0f, 0.7f, f), position.Z);
                var legOffset = new Vector3(0f, MathUtils.Lerp(0f, 7f, f), MathUtils.Lerp(0f, 28f, f));
                var legScale = new Vector3(1f, 1f, MathUtils.Lerp(1f, 0.5f, f));
                if (body != null) m_boneTransforms[body.Index] = Matrix.CreateRotationY(remote.Yaw) * Matrix.CreateTranslation(bodyPos);
                if (head != null) m_boneTransforms[head.Index] = Matrix.CreateRotationX(MathUtils.Clamp(remote.Pitch, -0.8f, 0.8f));
                if (hand1 != null) m_boneTransforms[hand1.Index] = Matrix.CreateRotationX(-arms);
                if (hand2 != null) m_boneTransforms[hand2.Index] = Matrix.CreateRotationX(arms);
                if (leg1 != null) m_boneTransforms[leg1.Index] = Matrix.CreateRotationX(legs * (1f - 0.5f * f)) * Matrix.CreateTranslation(legOffset) * Matrix.CreateScale(legScale);
                if (leg2 != null) m_boneTransforms[leg2.Index] = Matrix.CreateRotationX(-legs * (1f - 0.5f * f)) * Matrix.CreateTranslation(legOffset) * Matrix.CreateScale(legScale);
            }
            Process(model.RootBone, camera.ViewMatrix);
        }

        void Process(ModelBone bone, Matrix parent)
        {
            Matrix m = bone.Transform;
            var over = m_boneTransforms[bone.Index];
            if (over.HasValue)
            {
                Vector3 translation = m.Translation;
                m.Translation = Vector3.Zero;
                m *= over.Value;
                m.Translation += translation;
            }
            Matrix.MultiplyRestricted(ref m, ref parent, out m_absolute[bone.Index]);
            foreach (var child in bone.ChildBones) Process(child, m_absolute[bone.Index]);
        }

        static void QueueNames(SubsystemModelsRenderer renderer, Camera camera, IEnumerable<RemotePlayer> remotes)
        {
            BitmapFont font = LabelWidget.BitmapFont;
            FontBatch3D batch = null;
            foreach (var remote in remotes)
            {
                if (!remote.Visible || string.IsNullOrEmpty(remote.Name)) continue;
                var world = remote.Position + new Vector3(0f, 2.05f - 0.35f * remote.Crouch, 0f);
                float distance = Vector3.Distance(world, camera.ViewPosition);
                if (distance > 96f) continue;
                var position = Vector3.Transform(world, camera.ViewMatrix);
                if (position.Z >= 0f) continue;
                float scale = 0.005f * MathUtils.Max(1f, distance / 6f);
                var right = Vector3.TransformNormal(scale * Vector3.Normalize(Vector3.Cross(camera.ViewDirection, Vector3.UnitY)), camera.ViewMatrix);
                var down = Vector3.TransformNormal(-scale * Vector3.UnitY, camera.ViewMatrix);
                batch ??= renderer.PrimitivesRenderer.FontBatch(font, 1, DepthStencilState.None, RasterizerState.CullNoneScissor, BlendState.AlphaBlend, SamplerState.LinearClamp);
                batch.QueueText(remote.Name, position, right, down, new Color(255, 255, 255, 220), TextAnchor.HorizontalCenter | TextAnchor.Bottom);
            }
        }
    }
}
