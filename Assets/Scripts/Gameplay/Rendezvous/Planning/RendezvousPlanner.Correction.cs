using System;
using System.Collections.Generic;

public sealed partial class RendezvousPlanner
{
    private void CorrectFamily(List<double[]> seeds, SearchKind kind, List<Trial> accepted, ref int seedNumber)
    {
        Trial closest = null;
        bool converged = false;
        foreach (var seed in seeds)
        {
            progress?.SetIteration(++seedNumber, 0);
            Trial candidate = Correct(seed, kind);
            if (candidate == null || !HasMeaningfulBurns(candidate)) continue;
            if (closest == null || candidate.Cost < closest.Cost) closest = candidate;
            converged |= WithinValidationTolerance(candidate, settings);
            accepted.Add(candidate);
        }

        // Retry only the closest miss in an unsuccessful family with finer propagation.
        if (converged || closest == null) return;
        var rescued = Correct(closest.Parameters, kind, rescue: true);
        if (rescued != null && rescued.Cost < closest.Cost && HasMeaningfulBurns(rescued))
            accepted.Add(rescued);
    }

    private Trial Correct(double[] seed, SearchKind kind, double[] bias = null, bool rescue = false)
    {
        bool vector = kind == SearchKind.Vector;
        int limit = vector ? settings.VectorIterations : settings.ScalarIterations;
        if (rescue) limit = Math.Min(6, limit);
        float coastStep = rescue ? .5f : 2f;
        Trial Sample(double[] parameters) => Evaluate(parameters, kind, coastStep, bias);

        Trial current = Sample(seed);
        if (current == null || Accept(current, settings)) return current;
        int impulses = current.Burns.Length * (vector ? 3 : 1);
        // The vector route tag is metadata. The optional intercept time remains adjustable.
        int dimension = vector ? seed.Length - 1 : seed.Length;
        int rows = current.Residual.Length;
        var jacobian = new double[rows, dimension];
        double impulseStep = vector ? .5 : .2, timeStep = vector ? 2 : 1;
        double impulseLimit = vector ? 100 : 50, timeLimit = vector ? 60 : 30;

        bool BuildJacobian()
        {
            for (int j = 0; j < dimension; j++)
            {
                var shifted = (double[])current.Parameters.Clone();
                double h = j < impulses ? impulseStep : timeStep;
                shifted[j] += h;
                Trial perturbed = Sample(shifted);
                if (perturbed == null)
                {
                    h = -h;
                    shifted[j] = current.Parameters[j] + h;
                    perturbed = Sample(shifted);
                    if (perturbed == null) return false;
                }
                for (int i = 0; i < rows; i++)
                    jacobian[i, j] = (perturbed.Residual[i] - current.Residual[i]) / h;
            }
            return true;
        }

        if (!BuildJacobian()) return current;
        double damping = .001;
        int rejected = 0, rebuilds = 0;
        for (int iteration = 0; iteration < limit && !Accept(current, settings); iteration++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.SetIteration(progress.Seed, iteration + 1);
            if (!TryDampedStep(jacobian, current.Residual, damping, out var change)) break;
            var proposal = (double[])current.Parameters.Clone();
            for (int j = 0; j < dimension; j++)
            {
                double bound = j < impulses ? impulseLimit : timeLimit;
                proposal[j] += Math.Clamp(change[j], -bound, bound);
            }

            Trial next = Sample(proposal);
            if (next == null || next.Cost >= current.Cost)
            {
                damping *= 10;
                // Rebuild stale derivatives only after two consecutive failed steps.
                if (++rejected >= 2 && rebuilds < 2)
                {
                    rebuilds++;
                    rejected = 0;
                    damping = .001;
                    if (!BuildJacobian()) break;
                }
                else if (rejected >= 3) break;
                continue;
            }

            UpdateJacobian(jacobian, current, next);
            current = next;
            rejected = 0;
            damping = Math.Max(1e-7, damping * .3);
        }

        return current;
    }

    // Damped least squares: (J^T J + damping) delta = -J^T residual.
    private static bool TryDampedStep(double[,] jacobian, double[] residual, double damping, out double[] change)
    {
        int dimension = jacobian.GetLength(1), rows = residual.Length;
        var matrix = new double[dimension, dimension + 1];
        for (int i = 0; i < dimension; i++)
        {
            for (int j = 0; j < dimension; j++)
                for (int k = 0; k < rows; k++)
                    matrix[i, j] += jacobian[k, i] * jacobian[k, j];
            matrix[i, i] += damping * Math.Max(1, matrix[i, i]);
            for (int k = 0; k < rows; k++)
                matrix[i, dimension] -= jacobian[k, i] * residual[k];
        }

        return SolveLinear(matrix, out change);
    }

    // Broyden's rank-one update reuses the Jacobian after an accepted step.
    private static void UpdateJacobian(double[,] jacobian, Trial current, Trial next)
    {
        int dimension = jacobian.GetLength(1), rows = current.Residual.Length;
        double[] step = new double[dimension];
        double denom = 0;
        for (int j = 0; j < dimension; j++)
        {
            step[j] = next.Parameters[j] - current.Parameters[j];
            denom += step[j] * step[j];
        }

        if (denom > 1e-12)
            for (int i = 0; i < rows; i++)
            {
                double js = 0;
                for (int j = 0; j < dimension; j++)
                    js += jacobian[i, j] * step[j];
                double correction = (next.Residual[i] - current.Residual[i] - js) / denom;
                for (int j = 0; j < dimension; j++)
                    jacobian[i, j] += correction * step[j];
            }
    }

    // Reduce dV along the directions left free by the active encounter constraints.
    // The corrector restores the nonlinear encounter after each proposed step;
    // a cheaper candidate is retained only if it still satisfies the constraints.
    private Trial RefineFuel(Trial initial, SearchKind kind)
    {
        int burnParameters = initial.Burns.Length * (kind == SearchKind.Vector ? 3 : 1);
        // Derivatives and the base residual must use the same propagation accuracy.
        Trial current = Evaluate(initial.Parameters, kind);
        if (current == null)
            return initial;
        if (!Accept(current, settings))
            current = Correct(initial.Parameters, kind);
        if (current == null || !Accept(current, settings) || !HasMeaningfulBurns(current))
            return initial;
        // Intercepts have an independent coast endpoint after the last burn.
        // Only position is constrained; matching velocity would prevent contact
        // trajectories from using the extra timing freedom.
        bool intercept = settings.Goal.Mode == ArrivalMode.Intercept;
        int dimension = burnParameters + initial.Burns.Length + (intercept ? 1 : 0);
        int constraints = intercept ? 3 : 6;
        for (int iteration = 0; iteration < settings.FuelIterations; iteration++)
        {
            var jacobian = new double[constraints, dimension];
            var gradient = new double[dimension];
            var scales = new double[dimension];
            for (int j = 0; j < dimension; j++)
            {
                scales[j] = j < burnParameters ? 20 : 120;
                double h = j < burnParameters ? .5 : 2;
                var shifted = (double[])current.Parameters.Clone();
                shifted[j] += h;
                Trial perturbed = Evaluate(shifted, kind);
                if (perturbed == null)
                {
                    shifted[j] -= 2 * h;
                    h = -h;
                    perturbed = Evaluate(shifted, kind);
                }

                if (perturbed == null)
                    return current;
                for (int row = 0; row < constraints; row++)
                    jacobian[row, j] = (perturbed.Residual[row] - current.Residual[row]) / h * scales[j];
                gradient[j] = (perturbed.Dv - current.Dv) / h * scales[j];
            }

            // Normalize constraint rows so meters and velocity weighting do not
            // set the regularization strength or hide nearly coplanar directions.
            for (int row = 0; row < constraints; row++)
            {
                double norm = 0;
                for (int j = 0; j < dimension; j++)
                    norm += jacobian[row, j] * jacobian[row, j];
                norm = Math.Sqrt(Math.Max(norm, 1e-20));
                for (int j = 0; j < dimension; j++)
                    jacobian[row, j] /= norm;
            }

            var system = new double[constraints, constraints + 1];
            for (int row = 0; row < constraints; row++)
            {
                for (int col = 0; col < constraints; col++)
                    for (int j = 0; j < dimension; j++)
                        system[row, col] += jacobian[row, j] * jacobian[col, j];
                system[row, row] += 1e-8;
                for (int j = 0; j < dimension; j++)
                    system[row, constraints] += jacobian[row, j] * gradient[j];
            }

            if (!SolveLinear(system, out var multiplier))
                break;
            double largest = 0;
            for (int j = 0; j < dimension; j++)
            {
                for (int row = 0; row < constraints; row++)
                    gradient[j] -= jacobian[row, j] * multiplier[row];
                largest = Math.Max(largest, Math.Abs(gradient[j]));
            }

            if (largest < 1e-5)
                break;
            Trial improvement = null;
            for (double step = 1; step >= .25; step *= .5)
            {
                var proposal = (double[])current.Parameters.Clone();
                for (int j = 0; j < dimension; j++)
                    proposal[j] -= step * scales[j] * gradient[j] / largest;
                Trial candidate = Correct(proposal, kind);
                if (candidate != null && Accept(candidate, settings) && HasMeaningfulBurns(candidate) && candidate.Dv < current.Dv - .1)
                {
                    improvement = candidate;
                    break;
                }
            }

            if (improvement == null)
                break;
            current = improvement;
        }

        return current.Dv < initial.Dv ? current : initial;
    }

    // Gauss-Jordan elimination with partial pivoting on an augmented matrix.
    private static bool SolveLinear(double[,] augmentedMatrix, out double[] answer)
    {
        int dimension = augmentedMatrix.GetLength(0);
        answer = new double[dimension];
        for (int column = 0; column < dimension; column++)
        {
            int pivot = column;
            for (int i = column + 1; i < dimension; i++)
                if (Math.Abs(augmentedMatrix[i, column]) > Math.Abs(augmentedMatrix[pivot, column]))
                    pivot = i;
            if (Math.Abs(augmentedMatrix[pivot, column]) < 1e-12)
                return false;
            for (int j = column; j <= dimension; j++)
            {
                double previousValue = augmentedMatrix[column, j];
                augmentedMatrix[column, j] = augmentedMatrix[pivot, j];
                augmentedMatrix[pivot, j] = previousValue;
            }

            double divisor = augmentedMatrix[column, column];
            for (int j = column; j <= dimension; j++)
                augmentedMatrix[column, j] /= divisor;
            for (int i = 0; i < dimension; i++)
                if (i != column)
                {
                    double factor = augmentedMatrix[i, column];
                    for (int j = column; j <= dimension; j++)
                        augmentedMatrix[i, j] -= factor * augmentedMatrix[column, j];
                }
        }

        for (int i = 0; i < dimension; i++)
        {
            answer[i] = augmentedMatrix[i, dimension];
            if (!double.IsFinite(answer[i]))
                return false;
        }

        return true;
    }
}
