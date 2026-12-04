using UnityEngine;

namespace ApproachStudy
{
    /// <summary>
    /// The walking character. Created by the ExperimentController for each trial and moved by it every frame
    /// (via Tick) so motion and recording stay in sync.
    /// If the model has an Animator with a float parameter called "Speed", it is set to the walking speed while
    /// walking and to 0 while standing - handy for animated characters later.
    /// Footsteps: if the trial has footstep clips, a 3D sound source at the feet plays one every Step Length metres
    /// while the character walks, so the sound comes from where the character is.
    /// </summary>
    public class ApproachCharacter : MonoBehaviour
    {
        public enum Phase { Waiting, Walking, Holding, Finished }

        public Phase CurrentPhase { get; private set; }
        public bool IsVisible { get; private set; } = true;
        public string ModelName { get; private set; }
        public Vector3 PathStart { get; private set; }
        public Vector3 PathEnd { get; private set; }
        /// <summary>Footsteps played so far in this trial.</summary>
        public int FootstepCount { get; private set; }
        /// <summary>How footsteps are timed in this trial: Distance or AnimationEvents (Auto already resolved).</summary>
        public FootstepTiming ResolvedFootstepTiming { get; private set; } = FootstepTiming.Distance;

        /// <summary>Name of the Animation Event function that triggers a footstep.</summary>
        public const string FootstepEventName = "Footstep";

        const string AnimatorSpeedParameter = "Speed";

        TrialDefinition _def;
        float _timer;
        Animator _animator;
        bool _animatorHasSpeed;

        AudioSource _footsteps;
        float _distanceToNextStep;
        int _lastClip = -1;
        readonly System.Random _rng = new System.Random();

        /// <summary>Creates the character standing at <paramref name="start"/>, ready to walk to <paramref name="end"/>.</summary>
        /// <param name="fullVolumeDistance">Footsteps are at full volume within this distance (metres).</param>
        /// <param name="maxDistance">Footsteps stop getting quieter beyond this distance (metres).</param>
        public static ApproachCharacter Spawn(TrialDefinition def, Vector3 start, Vector3 end, Material cubeMaterial = null,
            float fullVolumeDistance = 1f, float maxDistance = 20f)
        {
            var root = new GameObject($"Character_{def.id}");
            Vector3 walkDir = end - start;
            walkDir.y = 0f;
            if (walkDir.sqrMagnitude < 1e-6f) walkDir = Vector3.forward;
            root.transform.SetPositionAndRotation(start, Quaternion.LookRotation(walkDir.normalized, Vector3.up));

            GameObject model;
            if (def.characterPrefab != null)
            {
                model = Instantiate(def.characterPrefab, root.transform, false);
                model.transform.localScale = def.characterPrefab.transform.localScale * def.scale;
                model.transform.localPosition = def.modelPositionOffset;
            }
            else
            {
                model = GameObject.CreatePrimitive(PrimitiveType.Cube);
                model.name = "Cube";
                Destroy(model.GetComponent<Collider>());
                model.transform.SetParent(root.transform, false);
                Vector3 size = def.cubeSize * def.scale;
                model.transform.localScale = size;
                model.transform.localPosition = new Vector3(0f, size.y * 0.5f, 0f) + def.modelPositionOffset;
                ExperimentController.ApplyMaterial(model.GetComponent<Renderer>(), cubeMaterial, def.cubeColor);

                // A dark "visor" at head height on the front, so you can see which way the cube faces.
                var visor = GameObject.CreatePrimitive(PrimitiveType.Cube);
                visor.name = "Visor";
                Destroy(visor.GetComponent<Collider>());
                visor.transform.SetParent(model.transform, false);
                visor.transform.localPosition = new Vector3(0f, 0.36f, 0.5f + 0.02f / Mathf.Max(size.z, 0.01f));
                visor.transform.localScale = new Vector3(0.7f, 0.07f / Mathf.Max(size.y, 0.01f), 0.04f / Mathf.Max(size.z, 0.01f));
                ExperimentController.ApplyMaterial(visor.GetComponent<Renderer>(), cubeMaterial, new Color(0.08f, 0.08f, 0.1f));
            }
            model.transform.localRotation = Quaternion.Euler(def.modelRotationOffset);

            var character = root.AddComponent<ApproachCharacter>();
            character.Init(def, start, end);
            character.CreateFootstepSource(fullVolumeDistance, maxDistance);
            return character;
        }

        void Init(TrialDefinition def, Vector3 start, Vector3 end)
        {
            _def = def;
            ModelName = def.ModelName;
            PathStart = start;
            PathEnd = end;
            transform.position = start;
            CurrentPhase = Phase.Waiting;
            _timer = def.startDelay;

            _animator = GetComponentInChildren<Animator>();
            if (_animator != null && _animator.runtimeAnimatorController != null)
                foreach (var p in _animator.parameters)
                    if (p.type == AnimatorControllerParameterType.Float && p.name == AnimatorSpeedParameter)
                        _animatorHasSpeed = true;
            SetAnimatorSpeed(0f);
            ResolveFootstepTiming();
        }

        void ResolveFootstepTiming()
        {
            bool hasEvents = false;
            if (_animator != null && _animator.runtimeAnimatorController != null)
                foreach (var clip in _animator.runtimeAnimatorController.animationClips)
                    foreach (var e in clip.events)
                        if (e.functionName == FootstepEventName) hasEvents = true;

            switch (_def.footstepTiming)
            {
                case FootstepTiming.Distance:
                    ResolvedFootstepTiming = FootstepTiming.Distance; break;
                case FootstepTiming.AnimationEvents:
                    ResolvedFootstepTiming = FootstepTiming.AnimationEvents;
                    if (!hasEvents)
                        Debug.LogWarning($"[ApproachStudy] Trial '{_def.id}': Footstep Timing is Animation Events, but the model's animations " +
                                         $"have no '{FootstepEventName}' events, so it will be silent.");
                    break;
                default:
                    ResolvedFootstepTiming = hasEvents ? FootstepTiming.AnimationEvents : FootstepTiming.Distance; break;
            }

            // Animation Events are sent to components on the Animator's GameObject, so put a relay there.
            if (ResolvedFootstepTiming == FootstepTiming.AnimationEvents && _animator != null)
                _animator.gameObject.AddComponent<FootstepEventRelay>().character = this;
        }

        /// <summary>Called by FootstepEventRelay when the walk animation reaches a 'Footstep' event.</summary>
        internal void OnAnimationFootstep()
        {
            if (ResolvedFootstepTiming == FootstepTiming.AnimationEvents && CurrentPhase == Phase.Walking) PlayFootstep();
        }

        /// <summary>Advances the character by <paramref name="dt"/> seconds.</summary>
        public void Tick(float dt)
        {
            switch (CurrentPhase)
            {
                case Phase.Waiting:
                    _timer -= dt;
                    if (_timer <= 0f)
                    {
                        CurrentPhase = Phase.Walking;
                        SetAnimatorSpeed(_def.speed);
                        if (ResolvedFootstepTiming == FootstepTiming.Distance) PlayFootstep();   // first step as it sets off
                        _distanceToNextStep = _def.stepLength;
                    }
                    break;

                case Phase.Walking:
                    Vector3 before = transform.position;
                    transform.position = Vector3.MoveTowards(transform.position, PathEnd, Mathf.Max(0.01f, _def.speed) * dt);
                    _distanceToNextStep -= Vector3.Distance(before, transform.position);
                    if (ResolvedFootstepTiming == FootstepTiming.Distance && _distanceToNextStep <= 0f)
                    {
                        PlayFootstep();
                        _distanceToNextStep += _def.stepLength;
                        if (_distanceToNextStep <= 0f) _distanceToNextStep = _def.stepLength;   // after a long frame
                    }
                    if ((transform.position - PathEnd).sqrMagnitude < 1e-8f)
                    {
                        SetAnimatorSpeed(0f);
                        if (_def.endBehaviour == EndBehaviour.WalkPastThenVanish)
                        {
                            Finish(hide: true);
                        }
                        else
                        {
                            CurrentPhase = Phase.Holding;
                            _timer = _def.holdTime;
                        }
                    }
                    break;

                case Phase.Holding:
                    _timer -= dt;
                    if (_timer <= 0f) Finish(hide: _def.endBehaviour == EndBehaviour.StopThenVanish);
                    break;
            }
        }

        void Finish(bool hide)
        {
            CurrentPhase = Phase.Finished;
            if (hide) SetVisible(false);
        }

        public void SetVisible(bool visible)
        {
            IsVisible = visible;
            foreach (var r in GetComponentsInChildren<Renderer>(true)) r.enabled = visible;
        }

        void CreateFootstepSource(float fullVolumeDistance, float maxDistance)
        {
            if (!_def.HasFootsteps) return;
            var go = new GameObject("Footsteps");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(0f, 0.05f, 0f);   // at the feet

            _footsteps = go.AddComponent<AudioSource>();
            _footsteps.playOnAwake = false;
            _footsteps.loop = false;
            _footsteps.spatialBlend = 1f;                              // fully 3D: direction and distance from the head
            _footsteps.rolloffMode = AudioRolloffMode.Logarithmic;     // natural: about -6 dB per doubling of distance
            _footsteps.minDistance = fullVolumeDistance;
            _footsteps.maxDistance = Mathf.Max(maxDistance, fullVolumeDistance + 0.1f);
            _footsteps.dopplerLevel = 0f;                              // no pitch shift from the walking speed
            _footsteps.spatialize = true;                              // uses the project's spatializer plugin (HRTF) if one is set
        }

        void PlayFootstep()
        {
            if (_footsteps == null) return;
            var clips = _def.footstepClips;

            // Pick a random clip, avoiding the one just played when there is a choice.
            int valid = 0;
            foreach (var c in clips) if (c != null) valid++;
            int pick = _rng.Next(valid > 1 && _lastClip >= 0 ? valid - 1 : valid);
            int index = -1;
            for (int i = 0, n = 0; i < clips.Length; i++)
            {
                if (clips[i] == null || (valid > 1 && i == _lastClip)) continue;
                if (n++ == pick) { index = i; break; }
            }
            if (index < 0) return;
            _lastClip = index;

            float jitter = _def.footstepPitchVariation;
            _footsteps.pitch = 1f + (float)(_rng.NextDouble() * 2.0 - 1.0) * jitter;
            _footsteps.PlayOneShot(clips[index], _def.footstepVolume);
            FootstepCount++;
        }

        void SetAnimatorSpeed(float value)
        {
            if (_animatorHasSpeed) _animator.SetFloat(AnimatorSpeedParameter, value);
        }
    }
}
